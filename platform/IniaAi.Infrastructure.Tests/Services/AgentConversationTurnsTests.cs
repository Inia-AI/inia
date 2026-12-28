using System.Collections.Concurrent;
using System.Data.Common;
using ErrorOr;
using IniaAi.Application.Common.Interfaces.Delegates;
using IniaAi.Application.Common.Interfaces.Persistence;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Application.Common.Services;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration;
using IniaAi.Configuration.Platform;
using IniaAi.Configuration.Storage;
using IniaAi.Core.Documents;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.TokenUsage.Enums;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Persistence.UserData.Repositories;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.Infrastructure.Persistence.Services;
using IniaAi.Infrastructure.Persistence.UserData;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Persistence.UserData.UnitOfWork;
using IniaAi.Infrastructure.Services;
using IniaAi.Infrastructure.Storage;
using IniaAi.Services.Jobs;
using IniaAi.Testing;
using IniaAi.Testing.DependencyInjection;
using IniaAi.Testing.DependencyInjection.Mocks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ServiceProvider = Microsoft.Extensions.DependencyInjection.ServiceProvider;
using TokenExecutionContext = IniaAi.Domain.Entities.TokenUsage.Enums.ExecutionContext;

namespace IniaAi.Infrastructure.Tests.Services;

/// <summary>
/// The shared turn layer's per-user conversations, busy refusal, deployment cap, idle rule and host purposes,
/// through the real turn service, job service, ledger and reaper against a SQLite UserData
/// database. A turn is held in flight by its consumer's staging, which waits on the test's gate;
/// no runner is registered, so a released turn settles Failed without a model call.
/// </summary>
public sealed class AgentConversationTurnsTests : IAsyncDisposable
{
    private const string ORG = "org-turns";
    private const string OTHER_ORG = "org-other";
    private const string ANALYST = "analyst-one";
    private const string SECOND_ANALYST = "analyst-two";
    private const string THIRD_ANALYST = "analyst-three";
    private const string EDITOR_PURPOSE = "edchat";
    private const string MODEL = "claude-sonnet-5-5";
    private const string FIRST_RUN = "run-1";
    private const string SECOND_RUN = "run-2";
    private const string THIRD_RUN = "run-3";
    private const int SETTLE_TIMEOUT_SECONDS = 10;
    private const string API_HOST = "api";
    private const string RECREATED_CONTAINER_HOST = "3f9c2a1b7d4e/IniaAi.WebApi";
    private const string UNREACHABLE_STORE = FileStorageProviders.S3;
    private const decimal CEILING = 3m;
    private const decimal SETTLED_COST = 0.5m;

    // A file database with a connection per context: turns run on job threads beside the test's
    // own reads, and one shared in-memory connection is not safe across threads.
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"conversation-turns-{Guid.NewGuid():N}.db");
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _gates = new();
    private readonly ReportAgentSettings _report = new() { MaxRunningTurnsPerDeployment = 2, MaxRunningTurnsPerOrganization = 100 };
    private readonly WatchStatements _statements = new();
    private readonly ConcurrentDictionary<string, int> _prunes = new();
    private readonly ConcurrentDictionary<string, int> _unfinished = new();
    private ServiceProvider _provider;

    public AgentConversationTurnsTests()
    {
        SqliteUserDataSchema.CreateFileDatabase(ConnectionString);
        _provider = Build(EDITOR_PURPOSE, ReportAgentConversation.PURPOSE);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (TaskCompletionSource gate in _gates.Values)
        {
            _ = gate.TrySetResult();
        }

        await _provider.GetRequiredService<IJobsService>().StopEveryJobAsync();
        await _provider.DisposeAsync();
        File.Delete(_databasePath);
    }

    private string ConnectionString => $"DataSource={_databasePath};Pooling=False";

    private IAgentConversationTurns Turns => _provider.GetRequiredService<IAgentConversationTurns>();

    [Fact]
    public async Task ReportConversation_TwoAnalystsOnOneReport_EachHoldTheirOwn_AndBothRunAtOnce()
    {
        AgentConversation mine = await OpenReportAsync(FIRST_RUN, ANALYST);
        AgentConversation theirs = await OpenReportAsync(FIRST_RUN, SECOND_ANALYST);
        Assert.NotEqual(mine.Id, theirs.Id);
        Assert.Equal(mine.Id, (await OpenReportAsync(FIRST_RUN, ANALYST)).Id);
        Assert.Null(await Turns.FindAsync(Scope(ANALYST), theirs.Id, TestContext.Current.CancellationToken));

        AgentConversationTurn first = (await SendAsync(mine, ANALYST, "Why is the fee 2%?")).Value;
        AgentConversationTurn second = (await SendAsync(theirs, SECOND_ANALYST, "Which page says so?")).Value;
        ErrorOr<AgentConversationTurn> intoMine = await SendAsync(mine, SECOND_ANALYST, "And the year before?");
        ErrorOr<Success> stopMine = await Turns.CancelAsync(
            new AgentConversationTurnKey(ORG, SECOND_ANALYST, ReportAgentConversation.PURPOSE, first.Id),
            TestContext.Current.CancellationToken);

        await UntilAsync(() => ReadTurn(first.Id).DispatchedAt is not null && ReadTurn(second.Id).DispatchedAt is not null);
        Assert.Equal(AgentConversationErrors.NOT_FOUND_CODE, intoMine.FirstError.Code);
        Assert.Equal(AgentConversationErrors.NOT_FOUND_CODE, stopMine.FirstError.Code);
        Assert.True(ReadTurn(first.Id).Status.IsInFlight());
        Assert.Equal((1, 1), (first.Number, second.Number));
        Assert.Equal(mine.Id, (await Turns.FindAsync(Scope(ANALYST), mine.Id, TestContext.Current.CancellationToken))!.Id);
        Assert.Equal(theirs.Id, Assert.Single(await Turns.ListAsync(Scope(SECOND_ANALYST), TestContext.Current.CancellationToken)).Id);
    }

    [Fact]
    public async Task ReportConversation_TwoAnalystsMessages_CountTogetherAgainstTheOrganizationsCap()
    {
        _report.MaxRunningTurnsPerDeployment = 4;
        _report.MaxRunningTurnsPerOrganization = 2;
        AgentConversationTurn first = (await SendAsync(await OpenReportAsync(FIRST_RUN, ANALYST), ANALYST, "one")).Value;
        AgentConversationTurn second = (await SendAsync(await OpenReportAsync(FIRST_RUN, SECOND_ANALYST), SECOND_ANALYST, "two")).Value;
        AgentConversationTurn third = (await SendAsync(await OpenReportAsync(FIRST_RUN, THIRD_ANALYST), THIRD_ANALYST, "three")).Value;

        Assert.NotNull(first.DispatchedAt);
        Assert.NotNull(second.DispatchedAt);
        Assert.True(third.IsWaiting());
        Release(first.Id);
        await UntilAsync(() => ReadTurn(third.Id).DispatchedAt is not null);
    }

    [Fact]
    public async Task ReportConversation_AnAnalystContinuesAnOlderConversation_ButNeverRunsTwoMessagesOnOneReport()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        AgentConversation older = await OpenReportAsync(FIRST_RUN, ANALYST);
        AgentConversationTurn first = (await SendAsync(older, ANALYST, "first")).Value;
        Release(first.Id);
        await UntilSettledAsync(first.Id);
        AgentConversation newer = (await Turns.StartNewAsync(Scope(ANALYST), cancellationToken)).Value;
        AgentConversationTurn running = (await SendAsync(newer, ANALYST, "in the newer one")).Value;

        ErrorOr<AgentConversationTurn> intoOlder = await SendAsync(older, ANALYST, "back in the older one");
        ErrorOr<AgentConversationTurn> otherReport = await SendAsync(await OpenReportAsync(SECOND_RUN, ANALYST), ANALYST, "another report");
        Release(running.Id);
        await UntilSettledAsync(running.Id);
        ErrorOr<AgentConversationTurn> continued = await SendAsync(older, ANALYST, "back in the older one");

        Assert.Equal(AgentConversationErrors.ALREADY_RUNNING_CODE, intoOlder.FirstError.Code);
        Assert.False(otherReport.IsError);
        Assert.Equal((older.Id, 2), (continued.Value.ConversationId, continued.Value.Number));
    }

    [Fact]
    public async Task Dispatch_NeverStartsATurnOfAnotherOfTheHoldersConversations_WhileOneRunsOnTheSameReport()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        AgentConversation running = await OpenReportAsync(FIRST_RUN, ANALYST);
        string elsewhere = await SeedDispatchedTurnAsync(running, "another-host", DateTime.UtcNow);
        string waiting;
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            var racing = new AgentConversation { OrganizationId = ORG, UserId = ANALYST, Purpose = ReportAgentConversation.PURPOSE, SubjectId = FIRST_RUN, ModelId = MODEL };
            var turn = new AgentConversationTurn { ConversationId = racing.Id, UserId = ANALYST, Number = 1, UserMessage = "sent through a second host", ModelId = MODEL };
            context.AddRange(racing, turn);
            _ = await context.SaveChangesAsync(cancellationToken);
            waiting = turn.Id;
        }

        _ = await Turns.DispatchReadyAsync(cancellationToken);
        Assert.Null(ReadTurn(waiting).DispatchedAt);

        using (IServiceScope scope = _provider.CreateScope())
        {
            _ = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().AgentConversationTurns
                .Where(row => row.Id == elsewhere)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Status, AgentConversationTurnStatus.Completed), cancellationToken);
        }

        _ = await Turns.DispatchReadyAsync(cancellationToken);
        Assert.NotNull(ReadTurn(waiting).DispatchedAt);
    }

    [Fact]
    public async Task ReportConversation_AWaitingTurn_AlsoRefusesTheNextMessage()
    {
        _report.MaxRunningTurnsPerDeployment = 1;
        AgentConversation busy = await OpenReportAsync(FIRST_RUN, ANALYST);
        AgentConversation waiting = await OpenReportAsync(SECOND_RUN, ANALYST);
        AgentConversationTurn running = (await SendAsync(busy, ANALYST, "first")).Value;
        await UntilAsync(() => ReadTurn(running.Id).DispatchedAt is not null);

        AgentConversationTurn held = (await SendAsync(waiting, ANALYST, "second")).Value;
        ErrorOr<AgentConversationTurn> refused = await SendAsync(waiting, ANALYST, "third");

        Assert.True(held.IsWaiting());
        Assert.Equal(AgentConversationErrors.ALREADY_RUNNING_CODE, refused.FirstError.Code);
    }

    [Fact]
    public async Task ReportConversation_AnotherOrganization_IsNotFound()
    {
        AgentConversation opened = await OpenReportAsync(FIRST_RUN, ANALYST);

        ErrorOr<AgentConversationTurn> refused = await Turns.SubmitAsync(
            new AgentConversationSubmission(OTHER_ORG, ANALYST, ReportAgentConversation.PURPOSE, opened.Id, "hello", MODEL, null),
            TestContext.Current.CancellationToken);

        Assert.Equal(AgentConversationErrors.NOT_FOUND_CODE, refused.FirstError.Code);
    }

    [Fact]
    public async Task StartNew_IsRefusedWhileAnyOfTheAnalystsMessagesRuns_ReusesAnEmptyNewest_AndKeepsEveryConversationLive()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        AgentConversation first = (await Turns.StartNewAsync(Scope(ANALYST), cancellationToken)).Value;
        Assert.Equal(first.Id, (await Turns.StartNewAsync(Scope(ANALYST), cancellationToken)).Value.Id);

        AgentConversationTurn turn = (await SendAsync(first, ANALYST, "first")).Value;
        ErrorOr<AgentConversation> whileBusy = await Turns.StartNewAsync(Scope(ANALYST), cancellationToken);
        Assert.Equal(AgentConversationErrors.STILL_ANSWERING_CODE, whileBusy.FirstError.Code);
        Release(turn.Id);
        await UntilSettledAsync(turn.Id);

        AgentConversation second = (await Turns.StartNewAsync(Scope(ANALYST), cancellationToken)).Value;
        IReadOnlyList<AgentConversationSummary> listed = await Turns.ListAsync(Scope(ANALYST), cancellationToken);

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal([second.Id, first.Id], listed.Select(static row => row.Id));
        Assert.Equal((0, null), (listed[0].MessageCount, listed[0].FirstMessage));
        Assert.Equal((1, "first", false), (listed[1].MessageCount, listed[1].FirstMessage, listed[1].Answering));
        Assert.Empty(await Turns.ListAsync(Scope(SECOND_ANALYST), cancellationToken));
    }

    [Fact]
    public async Task EditorConversation_AMessageWhileBusy_WaitsInsteadOfBeingRefused()
    {
        AgentConversation editor = await SeedEditorConversationAsync(DateTime.UtcNow);
        AgentConversationTurn first = (await SendAsync(editor, ANALYST, "first", EDITOR_PURPOSE)).Value;
        await UntilAsync(() => ReadTurn(first.Id).DispatchedAt is not null);

        ErrorOr<AgentConversationTurn> second = await SendAsync(editor, ANALYST, "second", EDITOR_PURPOSE);

        Assert.False(second.IsError);
        Assert.True(second.Value.IsWaiting());
    }

    [Fact]
    public async Task DeploymentCap_OneUsersThirdTurnWaits_AndStartsWhenTheFirstSettles()
    {
        AgentConversationTurn first = (await SendAsync(await OpenReportAsync(FIRST_RUN, ANALYST), ANALYST, "one")).Value;
        AgentConversationTurn second = (await SendAsync(await OpenReportAsync(SECOND_RUN, ANALYST), ANALYST, "two")).Value;
        AgentConversationTurn third = (await SendAsync(await OpenReportAsync(THIRD_RUN, ANALYST), ANALYST, "three")).Value;

        Assert.NotNull(first.DispatchedAt);
        Assert.NotNull(second.DispatchedAt);
        Assert.True(third.IsWaiting());
        Assert.Equal(0, await Turns.DispatchReadyAsync(TestContext.Current.CancellationToken));

        Release(first.Id);
        await UntilSettledAsync(first.Id);

        await UntilAsync(() => ReadTurn(third.Id).DispatchedAt is not null);
        Assert.True(ReadTurn(second.Id).Status.IsInFlight());
    }

    [Fact]
    public async Task DeploymentCap_AFreedSlotGoesToTheOldestWaitingTurn_NotToANewMessage()
    {
        _report.MaxRunningTurnsPerDeployment = 1;
        AgentConversationTurn running = (await SendAsync(await OpenReportAsync(FIRST_RUN, ANALYST), ANALYST, "one")).Value;
        AgentConversationTurn older = (await SendAsync(await OpenReportAsync(SECOND_RUN, SECOND_ANALYST), SECOND_ANALYST, "two")).Value;
        await SettleInTheDatabaseAsync(running.Id);

        AgentConversationTurn newer = (await SendAsync(await OpenReportAsync(THIRD_RUN, THIRD_ANALYST), THIRD_ANALYST, "three")).Value;

        Assert.True(newer.IsWaiting());
        Assert.NotNull(ReadTurn(older.Id).DispatchedAt);
        Assert.Equal(0, await Turns.DispatchReadyAsync(TestContext.Current.CancellationToken));
        Assert.True(ReadTurn(newer.Id).IsWaiting());
    }

    [Fact]
    public async Task OrganizationCap_AFreedSlotGoesToTheOrganizationUnderItsCap_WhileAnOlderTurnOfABusyOneWaits()
    {
        _report.MaxRunningTurnsPerDeployment = 4;
        _report.MaxRunningTurnsPerOrganization = 2;
        AgentConversationTurn a1 = (await SendAsync(await OpenReportAsync("run-a1", ANALYST), ANALYST, "a1")).Value;
        AgentConversationTurn a2 = (await SendAsync(await OpenReportAsync("run-a2", ANALYST), ANALYST, "a2")).Value;
        AgentConversationTurn b1 = (await SendAsync(await OpenReportAsync("run-b1", THIRD_ANALYST, OTHER_ORG), THIRD_ANALYST, "b1", organizationId: OTHER_ORG)).Value;
        AgentConversationTurn b2 = (await SendAsync(await OpenReportAsync("run-b2", THIRD_ANALYST, OTHER_ORG), THIRD_ANALYST, "b2", organizationId: OTHER_ORG)).Value;
        AgentConversationTurn a3 = (await SendAsync(await OpenReportAsync("run-a3", ANALYST), ANALYST, "a3")).Value;
        AgentConversationTurn b3 = (await SendAsync(await OpenReportAsync("run-b3", THIRD_ANALYST, OTHER_ORG), THIRD_ANALYST, "b3", organizationId: OTHER_ORG)).Value;
        Assert.All([a1, a2, b1, b2], turn => Assert.NotNull(turn.DispatchedAt));
        Assert.True(a3.IsWaiting());
        Assert.True(b3.IsWaiting());

        Release(b1.Id);
        await UntilSettledAsync(b1.Id);

        await UntilAsync(() => ReadTurn(b3.Id).DispatchedAt is not null);
        Assert.True(ReadTurn(a3.Id).IsWaiting());
    }

    [Fact]
    public async Task DeploymentCap_AFullCapWithSeveralWaitingConversations_ReadsNoConversationAndStartsNone()
    {
        _report.MaxRunningTurnsPerDeployment = 1;
        AgentConversationTurn running = (await SendAsync(await OpenReportAsync(FIRST_RUN, ANALYST), ANALYST, "one")).Value;
        AgentConversationTurn[] waiting =
        [
            (await SendAsync(await OpenReportAsync(SECOND_RUN, SECOND_ANALYST), SECOND_ANALYST, "two")).Value,
            (await SendAsync(await OpenReportAsync(THIRD_RUN, THIRD_ANALYST), THIRD_ANALYST, "three")).Value,
            (await SendAsync(await OpenReportAsync("run-4", THIRD_ANALYST, OTHER_ORG), THIRD_ANALYST, "four", organizationId: OTHER_ORG)).Value,
        ];
        Assert.NotNull(running.DispatchedAt);

        _statements.Reset();
        Assert.Equal(0, await Turns.DispatchReadyAsync(TestContext.Current.CancellationToken));

        // The waiting turns and the running counts: no statement for any waiting conversation.
        Assert.Equal(2, _statements.Count);
        Assert.All(waiting, turn => Assert.True(ReadTurn(turn.Id).IsWaiting()));
    }

    [Fact]
    public async Task Sweep_MoreOldTurnsThanOneSweepTakes_PrunesEveryTurnOnceOverRepeatedSweeps()
    {
        const int turnsPerSweep = 3;
        const int conversations = turnsPerSweep + 1;
        DateTime settledLongAgo = DateTime.UtcNow.AddDays(-ReportAgentConversation.EVIDENCE_RETENTION_DAYS - 1);
        List<string> turnIds = [];
        string? keptTrace = null;
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            for (int index = 0; index < conversations; index++)
            {
                var conversation = new AgentConversation
                {
                    OrganizationId = ORG,
                    UserId = ANALYST,
                    Purpose = ReportAgentConversation.PURPOSE,
                    SubjectId = $"run-old-{index}",
                    ModelId = MODEL,
                };
                var turn = new AgentConversationTurn
                {
                    ConversationId = conversation.Id,
                    UserId = ANALYST,
                    Number = 1,
                    UserMessage = "old",
                    ModelId = MODEL,
                    Status = AgentConversationTurnStatus.Completed,
                    RunCount = 2,
                    ActivityJson = "[]",
                    CompletedAt = settledLongAgo.AddMinutes(index),
                };
                _ = context.AgentConversations.Add(conversation);
                _ = context.AgentConversationTurns.Add(turn);
                turnIds.Add(turn.Id);
                foreach (int pass in new[] { 1, 2 })
                {
                    _ = context.Set<AgentRunTraceFile>().Add(Trace(AgentRunIds.ForConversationTurn(ReportAgentConversation.PURPOSE, conversation.Id, 1, pass)));
                }

                if (index == 0)
                {
                    AgentRunTraceFile newer = Trace(AgentRunIds.ForConversationTurn(ReportAgentConversation.PURPOSE, conversation.Id, 2, AgentRunIds.FIRST_PASS));
                    keptTrace = newer.Id;
                    _ = context.Set<AgentRunTraceFile>().Add(newer);
                }
            }

            _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var reaper = (AgentConversationReaper)_provider.GetRequiredService<IAgentConversationReaper>();
        reaper.TurnsPerSweep = turnsPerSweep;
        _ = await reaper.SweepAsync(TestContext.Current.CancellationToken);
        Assert.Equal(turnsPerSweep, _prunes.Count);
        _ = await reaper.SweepAsync(TestContext.Current.CancellationToken);
        _ = await reaper.SweepAsync(TestContext.Current.CancellationToken);

        Assert.Equal(turnIds.Order(StringComparer.Ordinal), _prunes.Keys.Order(StringComparer.Ordinal));
        Assert.All(_prunes.Values, count => Assert.Equal(1, count));
        using IServiceScope check = _provider.CreateScope();
        UserDataDbContext read = check.ServiceProvider.GetRequiredService<UserDataDbContext>();
        Assert.Equal(0, await read.AgentConversationTurns.CountAsync(row => row.PrunedAt == null || row.ActivityJson != null, TestContext.Current.CancellationToken));
        AgentRunTraceFile left = Assert.Single(await read.Set<AgentRunTraceFile>().AsNoTracking().ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(keptTrace, left.Id);
    }

    [Fact]
    public async Task Sweep_ABundleWhoseBytesCannotBeDeletedAndAPassPastRunCount_StillPruneEveryOldTurnAndItsTraces()
    {
        DateTime settledLongAgo = DateTime.UtcNow.AddDays(-ReportAgentConversation.EVIDENCE_RETENTION_DAYS - 1);
        var conversation = new AgentConversation
        {
            OrganizationId = ORG,
            UserId = ANALYST,
            Purpose = ReportAgentConversation.PURPOSE,
            SubjectId = "run-bundles",
            ModelId = MODEL,
        };
        AgentConversationTurn[] turns = [.. Enumerable.Range(1, 2).Select(number => new AgentConversationTurn
        {
            ConversationId = conversation.Id,
            UserId = ANALYST,
            Number = number,
            UserMessage = "old",
            ModelId = MODEL,
            Status = AgentConversationTurnStatus.Completed,
            RunCount = 1,
            ActivityJson = "[]",
            CompletedAt = settledLongAgo.AddMinutes(number),
        })];
        string Run(int turn, int pass) => AgentRunIds.ForConversationTurn(ReportAgentConversation.PURPOSE, conversation.Id, turn, pass);
        AgentRunTraceFile otherTurn = Trace(Run(12, AgentRunIds.FIRST_PASS));
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            _ = context.AgentConversations.Add(conversation);
            context.AgentConversationTurns.AddRange(turns);
            context.Set<AgentRunSessionBundle>().AddRange(
                Bundle(conversation.Id, 1, Run(1, AgentRunIds.FIRST_PASS), UNREACHABLE_STORE),
                Bundle(conversation.Id, 2, Run(2, AgentRunIds.FIRST_PASS), FileStorageProviders.DATABASE));
            context.Set<AgentRunTraceFile>().AddRange(
                Trace(Run(1, AgentRunIds.FIRST_PASS)), Trace(Run(1, 3)), Trace(Run(2, AgentRunIds.FIRST_PASS)), otherTurn);
            _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        _ = await _provider.GetRequiredService<IAgentConversationReaper>().SweepAsync(TestContext.Current.CancellationToken);

        using IServiceScope check = _provider.CreateScope();
        UserDataDbContext read = check.ServiceProvider.GetRequiredService<UserDataDbContext>();
        Assert.All(
            await read.AgentConversationTurns.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken),
            turn => Assert.True(turn.PrunedAt is not null && turn.ActivityJson is null));
        Assert.Empty(await read.Set<AgentRunSessionBundle>().AsNoTracking().ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(otherTurn.Id, Assert.Single(await read.Set<AgentRunTraceFile>().AsNoTracking().ToListAsync(TestContext.Current.CancellationToken)).Id);
        Assert.Equal(2, _prunes.Count);
    }

    [Fact]
    public async Task Send_AFaultWhileStartingAnotherConversationsTurn_StillAcceptsTheMessageOnce()
    {
        _report.MaxRunningTurnsPerDeployment = 1;
        AgentConversationTurn running = (await SendAsync(await OpenReportAsync(FIRST_RUN, ANALYST), ANALYST, "one")).Value;
        AgentConversationTurn waiting = (await SendAsync(await OpenReportAsync(SECOND_RUN, SECOND_ANALYST), SECOND_ANALYST, "two")).Value;
        await SettleInTheDatabaseAsync(running.Id);
        AgentConversation third = await OpenReportAsync(THIRD_RUN, THIRD_ANALYST);
        _statements.FailWhen = command => WatchStatements.Names(command, "UPDATE", waiting.Id);

        ErrorOr<AgentConversationTurn> sent = await SendAsync(third, THIRD_ANALYST, "three");

        Assert.False(sent.IsError);
        Assert.Null(_statements.FailWhen);
        using IServiceScope scope = _provider.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().AgentConversationTurns
            .CountAsync(row => row.ConversationId == third.Id, TestContext.Current.CancellationToken));
        Assert.True(ReadTurn(waiting.Id).IsWaiting());
    }

    [Fact]
    public async Task Cancel_AWaitingTurnThatAPassStartsFirst_IsStoppedAsADispatchedTurn()
    {
        _report.MaxRunningTurnsPerDeployment = 1;
        AgentConversationTurn running = (await SendAsync(await OpenReportAsync(FIRST_RUN, ANALYST), ANALYST, "one")).Value;
        AgentConversationTurn waiting = (await SendAsync(await OpenReportAsync(SECOND_RUN, ANALYST), ANALYST, "two")).Value;
        _statements.HoldWhen = command => WatchStatements.Names(command, "UPDATE", waiting.Id);
        _statements.SignalAfter = command => WatchStatements.Names(command, "SELECT", waiting.Id);

        Release(running.Id);
        await _statements.Held.Task.WaitAsync(TimeSpan.FromSeconds(SETTLE_TIMEOUT_SECONDS), TestContext.Current.CancellationToken);
        Task<ErrorOr<Success>> cancel = Turns.CancelAsync(
            new AgentConversationTurnKey(ORG, ANALYST, ReportAgentConversation.PURPOSE, waiting.Id), TestContext.Current.CancellationToken);
        await _statements.Read.Task.WaitAsync(TimeSpan.FromSeconds(SETTLE_TIMEOUT_SECONDS), TestContext.Current.CancellationToken);
        _ = _statements.HeldUntil.TrySetResult();

        Assert.False((await cancel).IsError);
        await UntilAsync(() => ReadTurn(waiting.Id).Status == AgentConversationTurnStatus.Cancelled);
    }

    [Fact]
    public async Task Cancel_TheHolderStopsTheirReportTurn_AColleagueAndAnotherOrganizationCannot()
    {
        AgentConversation opened = await OpenReportAsync(FIRST_RUN, ANALYST);
        AgentConversationTurn turn = (await SendAsync(opened, ANALYST, "first")).Value;
        await UntilAsync(() => ReadTurn(turn.Id).DispatchedAt is not null);

        ErrorOr<Success> byAColleague = await Turns.CancelAsync(
            new AgentConversationTurnKey(ORG, SECOND_ANALYST, ReportAgentConversation.PURPOSE, turn.Id), TestContext.Current.CancellationToken);
        ErrorOr<Success> byAnotherOrganization = await Turns.CancelAsync(
            new AgentConversationTurnKey(OTHER_ORG, ANALYST, ReportAgentConversation.PURPOSE, turn.Id), TestContext.Current.CancellationToken);
        Assert.Equal(AgentConversationErrors.NOT_FOUND_CODE, byAColleague.FirstError.Code);
        Assert.Equal(AgentConversationErrors.NOT_FOUND_CODE, byAnotherOrganization.FirstError.Code);
        Assert.True(ReadTurn(turn.Id).Status.IsInFlight());

        ErrorOr<Success> byTheHolder = await Turns.CancelAsync(
            new AgentConversationTurnKey(ORG, ANALYST, ReportAgentConversation.PURPOSE, turn.Id), TestContext.Current.CancellationToken);

        Assert.False(byTheHolder.IsError);
        await UntilAsync(() => ReadTurn(turn.Id).Status == AgentConversationTurnStatus.Cancelled);
        await UntilAsync(() => _unfinished.ContainsKey(turn.Id));
        Assert.Equal(1, _unfinished[turn.Id]);
    }

    /// <summary>That host cancels the run once it has recorded it, so the stop is accepted without a run to cancel.</summary>
    [Fact]
    public async Task Cancel_WhileTheTurnStartsOnAnotherHost_RecordsTheStopAndLeavesTheTurnToThatHost()
    {
        AgentConversation opened = await OpenReportAsync(FIRST_RUN, ANALYST);
        string turnId = await SeedDispatchedTurnAsync(opened, "another-host", DateTime.UtcNow);

        ErrorOr<Success> stopped = await Turns.CancelAsync(
            new AgentConversationTurnKey(ORG, ANALYST, ReportAgentConversation.PURPOSE, turnId), TestContext.Current.CancellationToken);

        Assert.False(stopped.IsError);
        Assert.NotNull(ReadTurn(turnId).StopRequestedAt);
        Assert.True(ReadTurn(turnId).Status.IsInFlight());
    }

    /// <summary>Between two runs the other host reads the stop before it starts the next, so the stop holds without a run to cancel.</summary>
    [Fact]
    public async Task Cancel_WhileAnotherHostIsBetweenTwoRuns_RecordsTheStop()
    {
        AgentConversation opened = await OpenReportAsync(FIRST_RUN, ANALYST);
        string turnId = await SeedDispatchedTurnAsync(opened, "another-host", DateTime.UtcNow, runCount: 1);

        ErrorOr<Success> stopped = await Turns.CancelAsync(
            new AgentConversationTurnKey(ORG, ANALYST, ReportAgentConversation.PURPOSE, turnId), TestContext.Current.CancellationToken);

        Assert.False(stopped.IsError);
        Assert.NotNull(ReadTurn(turnId).StopRequestedAt);
    }

    [Fact]
    public async Task CancelAndEnd_InAnEditorConversation_OnlyItsHolderActs()
    {
        AgentConversation editor = await SeedEditorConversationAsync(DateTime.UtcNow);
        AgentConversationTurn first = (await SendAsync(editor, ANALYST, "first", EDITOR_PURPOSE)).Value;
        AgentConversationTurn waiting = (await SendAsync(editor, ANALYST, "second", EDITOR_PURPOSE)).Value;

        ErrorOr<Success> byAnother = await Turns.CancelAsync(
            new AgentConversationTurnKey(ORG, SECOND_ANALYST, EDITOR_PURPOSE, first.Id), TestContext.Current.CancellationToken);
        await Turns.EndAsync(ORG, SECOND_ANALYST, EDITOR_PURPOSE, editor.Id, TestContext.Current.CancellationToken);
        Assert.Equal(AgentConversationErrors.NOT_FOUND_CODE, byAnother.FirstError.Code);
        Assert.True(ReadTurn(waiting.Id).IsWaiting());

        var changes = new ConcurrentQueue<AgentConversationTurnChanged>();
        _provider.GetRequiredService<IAgentConversationEvents>().TurnChanged += (_, change) => changes.Enqueue(change);
        await Turns.EndAsync(ORG, ANALYST, EDITOR_PURPOSE, editor.Id, TestContext.Current.CancellationToken);

        AgentConversationTurn ended = ReadTurn(waiting.Id);
        Assert.Equal(AgentConversationTurnStatus.Cancelled, ended.Status);
        Assert.Equal(AgentConversationTurnErrors.CONVERSATION_ENDED, ended.Error);
        Assert.Contains(changes, change => change.TurnId == waiting.Id && change.Status == AgentConversationTurnStatus.Cancelled);
    }

    [Fact]
    public async Task HostServingReports_NeverStartsRecoversOrSweepsEditorTurns()
    {
        await _provider.DisposeAsync();
        _provider = Build(ReportAgentConversation.PURPOSE);
        string host = _provider.GetRequiredService<AgentHostIdentity>().InstanceId;

        AgentConversation editor = await SeedEditorConversationAsync(DateTime.UtcNow);
        AgentConversationTurn editorWaiting = (await SendAsync(editor, ANALYST, "waits", EDITOR_PURPOSE)).Value;
        AgentConversation strandedEditor = await SeedEditorConversationAsync(DateTime.UtcNow);
        string strandedEditorTurn = await SeedDispatchedTurnAsync(strandedEditor, host, DateTime.UtcNow.AddDays(-1));
        AgentConversation strandedReport = await OpenReportAsync("run-stranded", ANALYST);
        string strandedReportTurn = await SeedDispatchedTurnAsync(strandedReport, host, DateTime.UtcNow.AddDays(-1));

        Assert.Equal(0, await Turns.DispatchReadyAsync(TestContext.Current.CancellationToken));
        IAgentConversationReaper reaper = _provider.GetRequiredService<IAgentConversationReaper>();
        Assert.Equal(1, await reaper.AbandonInFlightTurnsAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, await reaper.SettleOverdueTurnsAsync(TestContext.Current.CancellationToken));

        Assert.True(ReadTurn(editorWaiting.Id).IsWaiting());
        Assert.Equal(AgentConversationTurnStatus.Running, ReadTurn(strandedEditorTurn).Status);
        Assert.Equal(AgentConversationTurnStatus.Cancelled, ReadTurn(strandedReportTurn).Status);

        AgentConversationTurn report = (await SendAsync(await OpenReportAsync(FIRST_RUN, ANALYST), ANALYST, "starts")).Value;
        Assert.NotNull(report.DispatchedAt);
        Assert.Equal(host, report.HostInstanceId);
    }

    /// <summary>
    /// A deploy recreates the container under a new machine name. Recovery under that name misses
    /// the turn the old container left in flight, which keeps holding the deployment's cap; a host
    /// named by HostInstanceId, as the compose files name api and admin, abandons it at startup.
    /// </summary>
    [Fact]
    public async Task Redeploy_AHostNamedByHostInstanceId_RecoversTheTurnItsOldContainerLeftInFlight()
    {
        _report.MaxRunningTurnsPerDeployment = 1;
        await _provider.DisposeAsync();
        _provider = Build(new AgentConversationSettings { HostInstanceId = API_HOST }, ReportAgentConversation.PURPOSE);
        AgentConversationTurn held = (await SendAsync(await OpenReportAsync(FIRST_RUN, ANALYST), ANALYST, "held open")).Value;
        await UntilAsync(() => ReadTurn(held.Id).DispatchedAt is not null);
        Assert.Equal(API_HOST, ReadTurn(held.Id).HostInstanceId);

        await using ServiceProvider renamed = Build(
            new AgentConversationSettings { HostInstanceId = RECREATED_CONTAINER_HOST }, ReportAgentConversation.PURPOSE);
        Assert.Equal(0, await renamed.GetRequiredService<IAgentConversationReaper>().AbandonInFlightTurnsAsync(TestContext.Current.CancellationToken));
        Assert.True(ReadTurn(held.Id).Status.IsInFlight());
        Assert.True((await SendAsync(await OpenReportAsync(SECOND_RUN, ANALYST), ANALYST, "waits for the cap")).Value.IsWaiting());

        await using ServiceProvider named = Build(new AgentConversationSettings { HostInstanceId = API_HOST }, ReportAgentConversation.PURPOSE);
        Assert.Equal(1, await named.GetRequiredService<IAgentConversationReaper>().AbandonInFlightTurnsAsync(TestContext.Current.CancellationToken));
        Assert.Equal(AgentConversationTurnStatus.Cancelled, ReadTurn(held.Id).Status);
    }

    [Fact]
    public async Task Sweep_400DaysOn_KeepsTheReportConversation_AndDeletesTheIdleEditorOne()
    {
        DateTime longAgo = DateTime.UtcNow.AddDays(-400);
        AgentConversation editor = await SeedEditorConversationAsync(longAgo);
        AgentConversation report = await OpenReportAsync(FIRST_RUN, ANALYST);
        await AgeAsync(report.Id, longAgo);

        _ = await _provider.GetRequiredService<IAgentConversationReaper>().SweepAsync(TestContext.Current.CancellationToken);

        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        List<AgentConversation> left = await context.AgentConversations.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
        AgentConversation kept = Assert.Single(left);
        Assert.Equal(report.Id, kept.Id);
        Assert.Null(kept.EndedAt);
        Assert.DoesNotContain(left, row => row.Id == editor.Id);
    }

    [Fact]
    public async Task Sweep_AReportConversationEndedWithItsRun_IsDeleted()
    {
        AgentConversation report = await OpenReportAsync(FIRST_RUN, ANALYST);
        using (IServiceScope scope = _provider.CreateScope())
        {
            _ = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().AgentConversations
                .Where(row => row.Id == report.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(row => row.EndedAt, DateTime.UtcNow), TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, await _provider.GetRequiredService<IAgentConversationReaper>().SweepAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SpendCap_TwoSendsOnDifferentReportsAtTheSameMoment_WithRoomForOne_TheSecondWaitsForTheFirstAndIsRefused()
    {
        _report.DailySpendCapUsd = CEILING;
        AgentConversation first = await OpenReportAsync(FIRST_RUN, ANALYST);
        AgentConversation second = await OpenReportAsync(SECOND_RUN, SECOND_ANALYST);
        _statements.HoldWhen = static command => command.CommandText.Contains("SUM(", StringComparison.OrdinalIgnoreCase)
            && command.CommandText.Contains(nameof(AgentConversationTurn.CostUsd), StringComparison.Ordinal);

        Task<ErrorOr<AgentConversationTurn>> sendingFirst = SendAsync(first, ANALYST, "one");
        await _statements.Held.Task.WaitAsync(TimeSpan.FromSeconds(SETTLE_TIMEOUT_SECONDS), TestContext.Current.CancellationToken);
        Task<ErrorOr<AgentConversationTurn>> sendingSecond = SendAsync(second, SECOND_ANALYST, "two");
        _ = _statements.HeldUntil.TrySetResult();

        Assert.False((await sendingFirst).IsError);
        Assert.Equal(ReportAgentErrors.DAILY_SPEND_CAP_CODE, (await sendingSecond).FirstError.Code);
    }

    [Fact]
    public async Task SpendCap_TwoRunningTurnsReserveADailyCap_TheThirdIsRefused_AndASettledTurnsRealCostReplacesItsReservation()
    {
        _report.DailySpendCapUsd = (2 * CEILING) + SETTLED_COST;
        AgentConversationTurn one = (await SendAsync(await OpenReportAsync(FIRST_RUN, ANALYST), ANALYST, "one")).Value;
        AgentConversationTurn two = (await SendAsync(await OpenReportAsync(SECOND_RUN, ANALYST), ANALYST, "two")).Value;
        AgentConversation third = await OpenReportAsync(THIRD_RUN, ANALYST);
        Assert.NotNull(one.DispatchedAt);
        Assert.NotNull(two.DispatchedAt);
        Assert.Equal(ReportAgentErrors.DAILY_SPEND_CAP_CODE, (await SendAsync(third, ANALYST, "three")).FirstError.Code);

        _ = await _provider.GetRequiredService<AgentConversationLedger>().SettleAsync(
            one.Id, new AgentConversationVerdict(AgentConversationTurnStatus.Completed, "answer", SETTLED_COST, null));
        ErrorOr<AgentConversationTurn> admitted = await SendAsync(third, ANALYST, "three");
        ErrorOr<AgentConversationTurn> refused = await SendAsync(await OpenReportAsync("run-4", ANALYST), ANALYST, "four");

        Assert.False(admitted.IsError);
        Assert.Equal(ReportAgentErrors.DAILY_SPEND_CAP_CODE, refused.FirstError.Code);
        Assert.Contains("00:00 UTC on", refused.FirstError.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpendCap_TheMonthlyCapAnAdminSet_IsCheckedFirst_AndNoCapLeavesOnlyTheDailyCap()
    {
        _report.DailySpendCapUsd = 2 * CEILING;
        AgentConversation report = await OpenReportAsync(FIRST_RUN, ANALYST);
        AgentConversationTurn earlier = (await SendAsync(report, ANALYST, "earlier")).Value;
        await SettleInTheDatabaseAsync(earlier.Id, CEILING, DateTime.UtcNow);
        await SetMonthlyCapAsync(CEILING + 1m);

        ErrorOr<AgentConversationTurn> refused = await SendAsync(report, ANALYST, "one");
        await SetMonthlyCapAsync(null);
        ErrorOr<AgentConversationTurn> admitted = await SendAsync(report, ANALYST, "one");

        Assert.Equal(ReportAgentErrors.MONTHLY_SPEND_CAP_CODE, refused.FirstError.Code);
        Assert.Contains("monthly Inia spending cap of $4.00", refused.FirstError.Description, StringComparison.Ordinal);
        Assert.Contains(" 1 ", refused.FirstError.Description, StringComparison.Ordinal);
        Assert.False(admitted.IsError);
    }

    [Fact]
    public async Task SpendCap_AnotherOrganizationsSpend_DoesNotCountAgainstThisOne()
    {
        _report.DailySpendCapUsd = CEILING;
        _ = (await SendAsync(await OpenReportAsync(FIRST_RUN, THIRD_ANALYST, OTHER_ORG), THIRD_ANALYST, "theirs", organizationId: OTHER_ORG)).Value;

        Assert.False((await SendAsync(await OpenReportAsync(SECOND_RUN, ANALYST), ANALYST, "ours")).IsError);
    }

    private ServiceProvider Build(params string[] servedPurposes)
    {
        return Build(new AgentConversationSettings(), servedPurposes);
    }

    private ServiceProvider Build(AgentConversationSettings settings, params string[] servedPurposes)
    {
        DbContextOptions<UserDataDbContext> options = new DbContextOptionsBuilder<UserDataDbContext>()
            .UseSqlite(ConnectionString)
            .AddInterceptors(_statements)
            .Options;

        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddScoped<UserDataDbContext>(_ => new SqliteUserDataDbContext(options));
        _ = services.AddScoped<IUserDataDbContext>(provider => provider.GetRequiredService<UserDataDbContext>());
        _ = services.AddScoped(typeof(IUserDataRepository<>), typeof(UserDataRepositoryWrapper<>));
        _ = services.AddScoped<IUserDataUnitOfWork, UserDataUnitOfWork>();
        _ = services.AddSingleton(Options.Create(_report));
        _ = services.AddScoped<ReportAgentSpendCaps>();
        _ = services.AddSingleton<IDbExceptionAnalyzer, DbExceptionAnalyzer>();
        _ = services.AddKeyedSingleton<IFileStorageService>(FileStorageProviders.DATABASE, new TestFileStorageService());
        _ = services.AddKeyedSingleton<IFileStorageService>(UNREACHABLE_STORE, new ThrowingFileStorageService());
        _ = services.AddSingleton<IFileStorageResolver>(provider => new FileStorageResolver(provider, NullLogger<FileStorageResolver>.Instance));
        _ = services.AddSingleton<IFileStorageManager>(provider => new FileStorageManager(
            provider.GetRequiredService<IFileStorageResolver>(),
            Options.Create(new FileStorageSettings { DefaultProvider = "Database" })));
        _ = services.AddSingleton(Options.Create(settings));
        _ = services.AddSingleton(new AgentConversationHostPurposes(servedPurposes));
        _ = services.AddAgentConversations();

        _ = services.AddTransient<IAgentConversationConsumer>(_ => new GatedConsumer(
            EDITOR_PURPOSE, new AgentConversationPolicy(7, 2, TimeSpan.FromMinutes(15)), UsageType.LlmEditorAgentChat, _gates, _prunes));
        _ = services.AddTransient<IAgentConversationConsumer>(provider => new GatedConsumer(
            ReportAgentConversation.PURPOSE, ReportAgentConversation.Policy(_report), UsageType.LlmReportAgentChat, _gates, _prunes)
        {
            Spend = provider.GetRequiredService<ReportAgentSpendCaps>(),
            Unfinished = _unfinished,
        });
        _ = services.AddTransient<IJobExecutor>(provider => new JobExecutor(
            NullLogger<JobExecutor>.Instance,
            provider.GetRequiredService<IServiceScopeFactory>(),
            documentProcessing: null!,
            workflowOutputService: null!,
            emailIntakeJobStage: null!,
            runInputStage: null!,
            runContentCheck: new PassRunContentCheck()));
        _ = services.AddSingleton<IJobsService>(provider => new JobsService(
            provider, NullLogger<JobsService>.Instance, Options.Create(new PlatformSettings())));
        ServiceProvider provider = services.BuildServiceProvider();

        using IServiceScope scope = provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        if (!context.Organizations.Any())
        {
            _ = context.Organizations.Add(new Organization("Turns organization", ORG));
            _ = context.Organizations.Add(new Organization("Other organization", OTHER_ORG));
            _ = context.SaveChanges();
        }

        return provider;
    }

    private async Task<AgentConversation> OpenReportAsync(string runId, string userId, string organizationId = ORG)
    {
        return (await Turns.StartNewAsync(new AgentConversationScope(organizationId, userId, ReportAgentConversation.PURPOSE, runId), TestContext.Current.CancellationToken)).Value;
    }

    private static AgentConversationScope Scope(string userId)
    {
        return new AgentConversationScope(ORG, userId, ReportAgentConversation.PURPOSE, FIRST_RUN);
    }

    private Task<ErrorOr<AgentConversationTurn>> SendAsync(
        AgentConversation conversation,
        string userId,
        string message,
        string purpose = ReportAgentConversation.PURPOSE,
        string organizationId = ORG)
    {
        return Turns.SubmitAsync(
            new AgentConversationSubmission(organizationId, userId, purpose, conversation.Id, message, MODEL, null),
            TestContext.Current.CancellationToken);
    }

    private static AgentRunSessionBundle Bundle(string conversationId, int round, string runExecutionId, string storageProvider)
    {
        return new AgentRunSessionBundle
        {
            OrganizationId = ORG,
            ConversationId = conversationId,
            Round = round,
            RunExecutionId = runExecutionId,
            Sha256 = "0",
            StorageProvider = storageProvider,
            StorageKey = $"bundle-{round}",
        };
    }

    private static AgentRunTraceFile Trace(string runExecutionId)
    {
        return new AgentRunTraceFile
        {
            OrganizationId = ORG,
            RunExecutionId = runExecutionId,
            Path = "trace.jsonl",
            Sha256 = "0",
            Content = [1],
        };
    }

    private async Task<AgentConversation> SeedEditorConversationAsync(DateTime lastActivityAt)
    {
        var conversation = new AgentConversation
        {
            OrganizationId = ORG,
            UserId = ANALYST,
            Purpose = EDITOR_PURPOSE,
            SubjectId = "WorkflowType",
            ModelId = MODEL,
            LastActivityAt = lastActivityAt,
        };

        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = context.AgentConversations.Add(conversation);
        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return conversation;
    }

    private async Task<string> SeedDispatchedTurnAsync(AgentConversation conversation, string host, DateTime dispatchedAt, int runCount = 0)
    {
        var turn = new AgentConversationTurn
        {
            ConversationId = conversation.Id,
            UserId = ANALYST,
            Number = 1,
            UserMessage = "left in flight",
            ModelId = MODEL,
            Status = AgentConversationTurnStatus.Running,
            JobId = "job-of-a-stopped-process",
            HostInstanceId = host,
            DispatchedAt = dispatchedAt,
            RunCount = runCount,
        };

        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = context.AgentConversationTurns.Add(turn);
        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return turn.Id;
    }

    private async Task AgeAsync(string conversationId, DateTime lastActivityAt)
    {
        using IServiceScope scope = _provider.CreateScope();
        _ = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().AgentConversations
            .Where(row => row.Id == conversationId)
            .ExecuteUpdateAsync(s => s.SetProperty(row => row.LastActivityAt, lastActivityAt), TestContext.Current.CancellationToken);
    }

    /// <summary>Settles a turn the way its job would, without the job starting the next turns.</summary>
    private Task SettleInTheDatabaseAsync(string turnId)
    {
        return SettleInTheDatabaseAsync(turnId, 0m, DateTime.UtcNow);
    }

    private async Task SettleInTheDatabaseAsync(string turnId, decimal costUsd, DateTime completedAt)
    {
        using IServiceScope scope = _provider.CreateScope();
        _ = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().AgentConversationTurns
            .Where(row => row.Id == turnId)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(row => row.Status, AgentConversationTurnStatus.Completed)
                    .SetProperty(row => row.CompletedAt, completedAt)
                    .SetProperty(row => row.CostUsd, costUsd),
                TestContext.Current.CancellationToken);
    }

    private async Task SetMonthlyCapAsync(decimal? capUsd)
    {
        using IServiceScope scope = _provider.CreateScope();
        _ = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().Organizations
            .Where(row => row.Id == ORG)
            .ExecuteUpdateAsync(s => s.SetProperty(row => row.ReportAgentMonthlySpendCapUsd, capUsd), TestContext.Current.CancellationToken);
    }

    private AgentConversationTurn ReadTurn(string turnId)
    {
        using IServiceScope scope = _provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<UserDataDbContext>().AgentConversationTurns
            .AsNoTracking()
            .Single(row => row.Id == turnId);
    }

    private void Release(string turnId)
    {
        _ = _gates.GetOrAdd(turnId, static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    private Task UntilSettledAsync(string turnId)
    {
        return UntilAsync(() => !ReadTurn(turnId).Status.IsInFlight());
    }

    private static Task UntilAsync(Func<bool> condition)
    {
        return Eventually.UntilAsync(
            condition, "the turn", TimeSpan.FromSeconds(SETTLE_TIMEOUT_SECONDS), cancellationToken: TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// A consumer whose staging waits until the test releases the turn, which holds the turn
    /// dispatched and in flight for as long as the test needs.
    /// </summary>
    private sealed class GatedConsumer : IAgentConversationConsumer
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _gates;
        private readonly ConcurrentDictionary<string, int> _prunes;
        private readonly UsageType _usageType;

        public GatedConsumer(
            string purpose,
            AgentConversationPolicy policy,
            UsageType usageType,
            ConcurrentDictionary<string, TaskCompletionSource> gates,
            ConcurrentDictionary<string, int> prunes)
        {
            Purpose = purpose;
            Policy = policy;
            _usageType = usageType;
            _gates = gates;
            _prunes = prunes;
        }

        public string Purpose { get; }

        public AgentConversationPolicy Policy { get; }

        /// <summary>The report consumer's spend caps; null admits every message.</summary>
        public ReportAgentSpendCaps? Spend { get; init; }

        /// <summary>How often the shared layer told the consumer that each turn ended unfinished.</summary>
        public ConcurrentDictionary<string, int>? Unfinished { get; init; }

        public Task<ErrorOr<Success>> AdmitAsync(AgentConversationSubmission submission, AgentConversation conversation, CancellationToken cancellationToken)
        {
            return Spend?.ReserveAsync(conversation.OrganizationId, conversation.SubjectId!, cancellationToken) ?? Task.FromResult<ErrorOr<Success>>(Result.Success);
        }

        public AgentConversationBilling Billing(AgentConversation conversation)
        {
            return new AgentConversationBilling(_usageType, TokenExecutionContext.WorkflowEditorAgent, "Test message");
        }

        public async Task<AgentConversationTurnRequest> StageTurnAsync(
            AgentConversationTurn turn,
            AgentConversation conversation,
            CancellationToken cancellationToken)
        {
            TaskCompletionSource gate = _gates.GetOrAdd(
                turn.Id, static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            await gate.Task.WaitAsync(cancellationToken);

            return new AgentConversationTurnRequest(turn.Id, turn.UserMessage);
        }

        public Task TurnUnfinishedAsync(string turnId, CancellationToken cancellationToken)
        {
            _ = Unfinished?.AddOrUpdate(turnId, 1, static (_, count) => count + 1);
            return Task.CompletedTask;
        }

        public Task PruneTurnsAsync(IReadOnlyList<string> turnIds, CancellationToken cancellationToken)
        {
            foreach (string turnId in turnIds)
            {
                _ = _prunes.AddOrUpdate(turnId, 1, static (_, count) => count + 1);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Counts the statements the database runs, and can fail or hold the next statement a test
    /// names, as a database fault or a slow write would.
    /// </summary>
    private sealed class WatchStatements : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        /// <summary>The statement that matches throws instead of running, once.</summary>
        public Func<DbCommand, bool>? FailWhen { get; set; }

        /// <summary>The statement that matches waits for <see cref="HeldUntil"/>, once.</summary>
        public Func<DbCommand, bool>? HoldWhen { get; set; }

        public TaskCompletionSource HeldUntil { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>A read that matches completes <see cref="Read"/> once it has run, once.</summary>
        public Func<DbCommand, bool>? SignalAfter { get; set; }

        public TaskCompletionSource Read { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public static bool Names(DbCommand command, string verb, string value)
        {
            return command.CommandText.TrimStart().StartsWith(verb, StringComparison.OrdinalIgnoreCase)
                && command.Parameters.Cast<DbParameter>().Any(parameter => value.Equals(parameter.Value));
        }

        public void Reset()
        {
            _ = Interlocked.Exchange(ref _count, 0);
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await SeeAsync(command);
            return result;
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (SignalAfter is { } signal && signal(command))
            {
                SignalAfter = null;
                _ = Read.TrySetResult();
            }

            return ValueTask.FromResult(result);
        }

        public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            await SeeAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await SeeAsync(command);
            return result;
        }

        private async Task SeeAsync(DbCommand command)
        {
            _ = Interlocked.Increment(ref _count);
            if (FailWhen is { } fail && fail(command))
            {
                FailWhen = null;
                throw new InvalidOperationException("The database refused the statement.");
            }

            if (HoldWhen is { } hold && hold(command))
            {
                HoldWhen = null;
                _ = Held.TrySetResult();
                await HeldUntil.Task;
            }
        }
    }
}
