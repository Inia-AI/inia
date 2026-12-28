using System.Collections.Concurrent;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using ErrorOr;
using IniaAi.Application.Common.Interfaces.Persistence;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Application.Common.Services;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Common.Interfaces.Services.AgentRuntime.Activity;
using IniaAi.Configuration;
using IniaAi.Configuration.Platform;
using IniaAi.Configuration.Storage;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.TokenUsage;
using IniaAi.Domain.Entities.TokenUsage.Enums;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Infrastructure.Persistence.Core.Contexts;
using IniaAi.Infrastructure.Persistence.Services;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Services;
using IniaAi.Services.Jobs;
using IniaAi.Testing.DependencyInjection;
using IniaAi.Testing.DependencyInjection.Mocks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TokenExecutionContext = IniaAi.Domain.Entities.TokenUsage.Enums.ExecutionContext;

namespace IniaAi.Infrastructure.Tests.Services;

/// <summary>
/// Conversation turns through the real shared layer — executor, trace collector and persister,
/// bundle custodian and reaper, ledger, conversation reaper, token usage service — against a
/// SQLite UserData database, so cascades, conditional updates and the CHECK constraint are the
/// schema's own. Only the runtime's HTTP client and, for one test, a storage that refuses deletes
/// stand in for the outside world.
/// </summary>
public sealed class AgentConversationRunnerTests : IDisposable
{
    private const string STEP_LABELS = "{\"steps\":[{\"label\":\"Read the Acme Holdings report\"}]}";
    private const string ORG_ID = "org-conversation";
    private const string USER_ID = "user-conversation";
    private const string SENDER_ID = "user-who-sent";
    private const string PURPOSE = "edchat";
    private const string MODEL = "claude-opus-5";
    private const string OTHER_MODEL = "claude-haiku-5";
    private const decimal COST_PER_RUN = 0.04m;
    private const decimal TEARDOWN_COST = 0.07m;
    private const string TRACE_PATH = "trace/trace.ndjson";
    private const string OUT_PATH = "out/notes.md";
    private const string OTHER_HOST = "another-host/IniaAi.WebApp";
    private const string SETTLED_MARK = "settled ";
    private const string GATE_MESSAGE = "The checks failed. Fix these errors.";
    private const string STAMP =
        """{"bundleFormat":"1","sidecar":{"version":"0.3.1005","revision":"x"},"sdk":"2.0.44","model":"claude-opus-5"}""";

    private readonly SqliteConnection _connection = SqliteUserDataSchema.OpenInMemoryDatabase();
    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _provider;
    private readonly StubAgentRuntimeClient _client = new();
    private readonly DeleteRefusingFileStorage _storage = new();
    private readonly Dictionary<string, byte[]> _bundles = [];
    private readonly AgentRuntimeSettings _runtimeSettings = new() { MaxRunPasses = 1, PollErrorTolerance = 0 };
    private readonly ConcurrentQueue<string> _unfinished = new();
    private readonly ConcurrentQueue<string> _dropped = new();
    private readonly BeforeStopIsWritten _beforeStop = new();

    public AgentConversationRunnerTests()
    {
        DbContextOptions<UserDataDbContext> userDataOptions = new DbContextOptionsBuilder<UserDataDbContext>()
            .UseSqlite(_connection).AddInterceptors(_beforeStop).Options;
        DbContextOptions<CoreDbContext> coreOptions = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase($"conversation-{Guid.NewGuid()}-core").Options;

        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddMemoryCache();
        _ = services.AddScoped<UserDataDbContext>(_ => new SqliteUserDataDbContext(userDataOptions));
        _ = services.AddScoped<IUserDataDbContext>(provider => provider.GetRequiredService<UserDataDbContext>());
        _ = services.AddScoped(_ => new CoreDbContext(coreOptions));
        _ = services.AddScoped<ICoreDbContext>(provider => provider.GetRequiredService<CoreDbContext>());
        _ = services.AddScoped<ITokenUsageService, TokenUsageService>();
        _ = services.AddSingleton<IFileStorageManager>(new FileStorageManager(
            new TestFileStorageResolver(_storage),
            Options.Create(new FileStorageSettings { DefaultProvider = "Database" })));
        _ = services.AddSingleton<IAgentRuntimeClient>(_client);
        _ = services.AddSingleton(Options.Create(_runtimeSettings));
        _ = services.AddSingleton(Options.Create(new AgentConversationSettings { OverdueMarginMinutes = 10 }));
        _ = services.AddSingleton<IDbExceptionAnalyzer, DbExceptionAnalyzer>();
        _ = services.AddSingleton<IAgentRunActivityFeed, AgentRunActivityFeed>();
        _ = services.AddSingleton<AgentRunPollGate>();
        _ = services.AddTransient<IAgentRunTraceCollector, AgentRunTraceCollector>();
        _ = services.AddTransient<IAgentRunTracePersister, AgentRunTracePersister>();
        _ = services.AddTransient<IAgentRunSessionBundleCustodian, AgentRunSessionBundleCustodian>();
        _ = services.AddTransient<IAgentRunSessionBundleReaper, AgentRunSessionBundleReaper>();
        _ = services.AddTransient<IAgentRunExecutor>(provider => new AgentRunExecutor(
            provider.GetRequiredService<IAgentRuntimeClient>(),
            provider.GetRequiredService<AgentRunPollGate>(),
            NullLogger<AgentRunExecutor>.Instance,
            provider.GetRequiredService<IAgentRunTraceCollector>(),
            provider.GetRequiredService<IAgentRunTracePersister>(),
            timeProvider: null,
            activityFeed: provider.GetRequiredService<IAgentRunActivityFeed>(),
            narrationTidier: null,
            bundleCustodian: provider.GetRequiredService<IAgentRunSessionBundleCustodian>()));
        _ = services.AddSingleton(new AgentConversationHostPurposes([PURPOSE]));
        _ = services.AddAgentConversations();
        _ = services.AddTransient<IAgentConversationRunner, AgentConversationRunner>();
        _ = services.AddTransient<IAgentConversationConsumer>(_ => new ConversationTestConsumer(_unfinished, _dropped));
        _ = services.AddSingleton<IJobsService>(provider => new JobsService(
            provider, NullLogger<JobsService>.Instance, Options.Create(new PlatformSettings())));
        _provider = services.BuildServiceProvider();

        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            _ = context.Organizations.Add(new Organization("Conversation organization", ORG_ID));
            _ = context.Users.Add(new User { Id = USER_ID, OrganizationId = ORG_ID, UserName = USER_ID, FirstName = "Agent", LastName = "User" });
            _ = context.SaveChanges();
        }

        RuntimeSucceedsEveryRun();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private string ThisHost => _provider.GetRequiredService<AgentHostIdentity>().InstanceId;

    [Fact]
    public async Task RunTurnAsync_FirstTurn_CompletesBillsAndTakesTheBundleIntoCustody()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);

        AgentConversationTurnOutcome outcome = await RunAsync(turn);

        string runId = $"{PURPOSE}-{conversation.Id}-t1";
        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Equal($"answer of {runId}", outcome.AnswerMarkdown);
        Assert.Equal(COST_PER_RUN, outcome.CostUsd);
        Assert.False(outcome.ResumedSession);
        Assert.Empty(_unfinished);

        AgentRunStartRequest started = Assert.Single(_client.StartRequests);
        Assert.Equal(runId, started.ExecutionId);
        Assert.Null(started.Continuation);
        Assert.Equal(MODEL, started.Model);
        Assert.Contains(runId, _client.CompletedExecutionIds);

        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

        AgentConversationTurn settled = await context.AgentConversationTurns.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(AgentConversationTurnStatus.Completed, settled.Status);
        Assert.Equal(runId, settled.RunExecutionId);
        Assert.Equal(COST_PER_RUN, settled.CostUsd);
        Assert.NotNull(settled.ActivityJson);

        AgentRunSessionBundle bundle = await context.AgentRunSessionBundles.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(conversation.Id, bundle.ConversationId);
        Assert.Null(bundle.BlockId);
        Assert.Equal(1, bundle.Round);

        Assert.All(
            await context.AgentRunTraceFiles.ToListAsync(TestContext.Current.CancellationToken),
            row => Assert.Null(row.BlockId));

        TokenUsage usage = await SpendRecordAsync(context);
        Assert.Equal(UsageType.LlmEditorAgentChat, usage.UsageType);
        Assert.Equal(TokenExecutionContext.WorkflowEditorAgent, usage.ExecutionContext);
        Assert.Equal(ORG_ID, usage.OrganizationId);
        Assert.Equal(USER_ID, usage.UserId);
        Assert.Equal(COST_PER_RUN, usage.Components.Single().Cost);
    }

    [Fact]
    public async Task RunTurnAsync_SpendIsRecordedUnderTheTurnsSender_NotTheConversationsOpener()
    {
        using (IServiceScope seed = _provider.CreateScope())
        {
            UserDataDbContext users = seed.ServiceProvider.GetRequiredService<UserDataDbContext>();
            _ = users.Users.Add(new User { Id = SENDER_ID, OrganizationId = ORG_ID, UserName = SENDER_ID, FirstName = "Second", LastName = "User" });
            _ = await users.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL, SENDER_ID);

        _ = await RunAsync(turn);

        using IServiceScope scope = _provider.CreateScope();
        TokenUsage usage = await SpendRecordAsync(scope.ServiceProvider.GetRequiredService<UserDataDbContext>());
        Assert.Equal(SENDER_ID, usage.UserId);
    }

    [Fact]
    public async Task RunTurnAsync_SendsNoAdmissionClass_UntilTheSettingIsOn()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);

        _ = await RunAsync(await AddTurnAsync(conversation, 1, MODEL));
        _runtimeSettings.SendAdmissionClass = true;
        _ = await RunAsync(await AddTurnAsync(conversation, 2, MODEL));

        Assert.Null(_client.StartRequests[0].AdmissionClass);
        Assert.Equal(AgentRunAdmissionClass.Chat, _client.StartRequests[1].AdmissionClass);
    }

    [Fact]
    public async Task RunTurnAsync_ContinuationRound_StillAsksForTheChatClass()
    {
        _runtimeSettings.SendAdmissionClass = true;
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);

        _ = await RunAsync(turn, resume: true, (round, _) => Task.FromResult(round.Round == 1
            ? AgentConversationRoundReview.Continue(GATE_MESSAGE)
            : AgentConversationRoundReview.Finish));

        Assert.Equal(2, _client.StartRequests.Count);
        Assert.NotNull(_client.StartRequests[1].Continuation);
        Assert.All(_client.StartRequests, request => Assert.Equal(AgentRunAdmissionClass.Chat, request.AdmissionClass));
    }

    [Fact]
    public async Task RunTurnAsync_RetryPass_StillAsksForTheChatClass()
    {
        _runtimeSettings.SendAdmissionClass = true;
        _runtimeSettings.MaxRunPasses = 2;
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        string firstRun = $"{PURPOSE}-{conversation.Id}-t1";
        Func<string, ErrorOr<AgentRunMonitor>> succeed = _client.OnGetRun!;
        _client.OnGetRun = id => id == firstRun
            ? new AgentRunMonitor
            {
                ExecutionId = id,
                Status = AgentRunStatus.Failed,
                Error = new AgentRunError(AgentRunSubtypes.INTERNAL_ERROR),
            }
            : succeed(id);

        AgentConversationTurnOutcome outcome = await RunAsync(turn);

        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Equal(2, _client.StartRequests.Count);
        Assert.Equal($"{PURPOSE}-{conversation.Id}-t1-p2", _client.StartRequests[1].ExecutionId);
        Assert.All(_client.StartRequests, request => Assert.Equal(AgentRunAdmissionClass.Chat, request.AdmissionClass));
    }

    /// <summary>
    /// The second turn continues the first turn's session: it carries the held bundle and the
    /// first turn's out/ files, and once it settles only its own bundle is kept.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_SecondTurn_ResumesTheFirstTurnsSession()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        _ = await RunAsync(await AddTurnAsync(conversation, 1, MODEL));

        AgentConversationTurnOutcome outcome = await RunAsync(await AddTurnAsync(conversation, 2, MODEL));

        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.True(outcome.ResumedSession);

        AgentRunStartRequest second = _client.StartRequests[1];
        Assert.Equal($"{PURPOSE}-{conversation.Id}-t2", second.ExecutionId);
        Assert.NotNull(second.Continuation);
        byte[] firstBundle = _bundles[$"{PURPOSE}-{conversation.Id}-t1"];
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(firstBundle)), second.Continuation.SessionBundleSha256);
        AgentRunRecarriedFile outFile = Assert.Single(second.Continuation.OutFiles);
        Assert.Equal("notes.md", outFile.Path);
        Assert.Equal("message two", second.Prompt);

        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        AgentRunSessionBundle kept = await context.AgentRunSessionBundles.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, kept.Round);
        Assert.True(await context.AgentConversationTurns.AllAsync(
            static row => row.Status == AgentConversationTurnStatus.Completed, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// With resuming off every turn starts fresh with the transcript, and no session
    /// bundle is bought, so nothing is billed for a continuation.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_ResumeOff_StartsFreshWithTheTranscript_AndKeepsNoBundle()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        _ = await RunAsync(await AddTurnAsync(conversation, 1, MODEL), resume: false);

        AgentConversationTurnOutcome outcome = await RunAsync(await AddTurnAsync(conversation, 2, MODEL), resume: false);

        Assert.False(outcome.ResumedSession);
        AgentRunStartRequest second = _client.StartRequests[1];
        Assert.Null(second.Continuation);
        Assert.Contains("message one", second.Prompt);
        Assert.Contains($"answer of {PURPOSE}-{conversation.Id}-t1", second.Prompt);
        Assert.EndsWith("message two", second.Prompt);
        Assert.Empty(_client.CheckpointFetchedExecutionIds);

        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        Assert.Empty(await context.AgentRunSessionBundles.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A transcript belongs to the model that produced it, so a conversation switched to another
    /// model starts fresh with the earlier messages repeated in the prompt.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_ModelChanged_StartsFreshWithTheTranscript()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        _ = await RunAsync(await AddTurnAsync(conversation, 1, MODEL));

        AgentConversationTurnOutcome outcome = await RunAsync(await AddTurnAsync(conversation, 2, OTHER_MODEL));

        Assert.False(outcome.ResumedSession);
        AgentRunStartRequest second = _client.StartRequests[1];
        Assert.Null(second.Continuation);
        Assert.Equal(OTHER_MODEL, second.Model);
        Assert.Contains("message one", second.Prompt);
        Assert.Contains($"answer of {PURPOSE}-{conversation.Id}-t1", second.Prompt);
        Assert.EndsWith("message two", second.Prompt);
    }

    [Fact]
    public async Task RunTurnAsync_FailedRun_SettlesFailedWithAPlainReason()
    {
        _client.OnGetRun = id => new AgentRunMonitor
        {
            ExecutionId = id,
            Status = AgentRunStatus.Failed,
            EstimatedCostUsd = COST_PER_RUN,
            Error = new AgentRunError(AgentRunSubtypes.BUDGET_EXHAUSTED),
        };
        AgentConversation conversation = await SeedConversationAsync(MODEL);

        AgentConversationTurnOutcome outcome = await RunAsync(await AddTurnAsync(conversation, 1, MODEL));

        Assert.Equal(AgentConversationTurnStatus.Failed, outcome.Status);
        Assert.Contains("spending limit", outcome.Error);
        Assert.Equal(COST_PER_RUN, outcome.CostUsd);
    }

    /// <summary>
    /// A fault outside the run never escapes the runner and never leaves the turn in flight.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_ClientThrowsOnStart_SettlesTheTurnFailedInsteadOfThrowing()
    {
        _client.OnStartRun = _ => throw new InvalidOperationException("the runtime client broke");
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);

        AgentConversationTurnOutcome outcome = await RunAsync(turn);

        Assert.Equal(AgentConversationTurnStatus.Failed, outcome.Status);
        Assert.Equal(AgentConversationTurnStatus.Failed, (await ReadTurnAsync(turn.Id)).Status);
    }

    [Fact]
    public async Task RunTurnAsync_RuntimeHasChatSwitchedOff_FailsOnceWithAClearMessage()
    {
        _runtimeSettings.SendAdmissionClass = true;
        _runtimeSettings.MaxRunPasses = 3;
        _client.OnStartRun = _ => Error.Failure(AgentRunAdmissionErrors.CHAT_DISABLED, "chat admission is off");
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);

        AgentConversationTurnOutcome outcome = await RunAsync(turn);

        Assert.Equal(AgentConversationTurnStatus.Failed, outcome.Status);
        Assert.Equal("The agent is not available on this deployment.", outcome.Error);
        Assert.Single(_client.StartRequests);
    }

    [Fact]
    public async Task RunTurnAsync_TurnRowMissing_ReturnsFailedInsteadOfThrowing()
    {
        AgentConversationTurnOutcome outcome = await _provider.GetRequiredService<IAgentConversationRunner>()
            .RunTurnAsync(new AgentConversationTurnRequest("no-such-turn", "hello"), TestContext.Current.CancellationToken);

        Assert.Equal(AgentConversationTurnStatus.Failed, outcome.Status);
        Assert.Empty(_client.StartRequests);
    }

    /// <summary>
    /// Another party settled the turn Cancelled at no cost while its run went on: the run's settle
    /// leaves the verdict alone and only adds the cost the row was missing, billed once.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_TurnCancelledElsewhereAtNoCost_KeepsCancelledAndTakesTheRealCost()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        _client.OnStartRun = request =>
        {
            using IServiceScope scope = _provider.CreateScope();
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            AgentConversationTurn row = context.AgentConversationTurns.Single(t => t.Id == turn.Id);
            row.Status = AgentConversationTurnStatus.Cancelled;
            row.CompletedAt = DateTime.UtcNow;
            _ = context.SaveChanges();
            return Running(request.ExecutionId);
        };

        AgentConversationTurnOutcome outcome = await RunAsync(turn);

        Assert.Equal(AgentConversationTurnStatus.Cancelled, outcome.Status);
        AgentConversationTurn settled = await ReadTurnAsync(turn.Id);
        Assert.Equal(AgentConversationTurnStatus.Cancelled, settled.Status);
        Assert.Null(settled.AnswerMarkdown);
        Assert.Equal(COST_PER_RUN, settled.CostUsd);

        using IServiceScope check = _provider.CreateScope();
        TokenUsage usage = await SpendRecordAsync(check.ServiceProvider.GetRequiredService<UserDataDbContext>());
        Assert.Equal(COST_PER_RUN, usage.Components.Single().Cost);
    }

    /// <summary>
    /// Stop cancels the run on the runtime, bills what it spent, and leaves the turn Cancelled.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_Cancelled_CancelsTheRunAndMarksTheTurnCancelled()
    {
        using var stop = new CancellationTokenSource();
        var cancelled = new Func<string, AgentRunMonitor>(id => new AgentRunMonitor
        {
            ExecutionId = id,
            Status = AgentRunStatus.Cancelled,
            EstimatedCostUsd = COST_PER_RUN,
        });
        _client.OnGetRun = id =>
        {
            if (stop.IsCancellationRequested)
            {
                return cancelled(id);
            }

            stop.Cancel();
            return Running(id);
        };
        _client.OnCancelRun = id => cancelled(id);
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);

        IAgentConversationRunner runner = _provider.GetRequiredService<IAgentConversationRunner>();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => runner.RunTurnAsync(Request(turn), stop.Token));

        Assert.Contains($"{PURPOSE}-{conversation.Id}-t1", _client.CancelledExecutionIds);
        AgentConversationTurn settled = await ReadTurnAsync(turn.Id);
        Assert.Equal(AgentConversationTurnStatus.Cancelled, settled.Status);
        Assert.Equal(COST_PER_RUN, settled.CostUsd);
    }

    [Fact]
    public async Task RunTurnAsync_PublishesActivityUnderTheConversation()
    {
        var seen = new List<AgentRunActivityEntry>();
        IAgentRunActivityFeed feed = _provider.GetRequiredService<IAgentRunActivityFeed>();
        feed.EntryChanged += (_, entry) => seen.Add(entry);
        AgentConversation conversation = await SeedConversationAsync(MODEL);

        _ = await RunAsync(await AddTurnAsync(conversation, 1, MODEL));

        Assert.NotEmpty(seen);
        Assert.All(seen, entry => Assert.Equal(conversation.Id, entry.Registration.ConversationId));
        Assert.All(seen, static entry => Assert.Null(entry.Registration.WorkflowExecutionId));
        Assert.Contains(seen, static entry => entry.Settled);
        Assert.NotEmpty(feed.SnapshotForConversation(ORG_ID, conversation.Id));
        Assert.Empty(feed.SnapshotForConversation("another-org", conversation.Id));
    }

    /// <summary>
    /// Retention ends the idle conversation and deletes it whole in the same pass: turns by
    /// cascade, bundle rows with their bytes, and the runs' evidence rows by run id prefix.
    /// </summary>
    [Fact]
    public async Task SweepAsync_DeletesTheIdleConversationWithItsBundlesAndEvidence()
    {
        AgentConversation idle = await SeedConversationAsync(MODEL);
        _ = await RunAsync(await AddTurnAsync(idle, 1, MODEL));
        AgentConversation active = await SeedConversationAsync(MODEL);
        _ = await RunAsync(await AddTurnAsync(active, 1, MODEL));
        string idleBundleKey = await AgeAsync(idle.Id);

        int deleted = await Reaper.SweepAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, deleted);
        using IServiceScope after = _provider.CreateScope();
        UserDataDbContext remaining = after.ServiceProvider.GetRequiredService<UserDataDbContext>();
        AgentConversation kept = await remaining.AgentConversations.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(active.Id, kept.Id);
        Assert.Null(kept.EndedAt);
        Assert.DoesNotContain(
            await remaining.AgentRunTraceFiles.ToListAsync(TestContext.Current.CancellationToken),
            row => row.RunExecutionId.Contains(idle.Id, StringComparison.Ordinal));
        Assert.NotEmpty(await remaining.AgentRunTraceFiles.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Single(await remaining.AgentConversationTurns.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Null(_storage.GetTestFile(ORG_ID, StorageCategories.AgentSessionBundles, idleBundleKey));
    }

    /// <summary>
    /// A conversation still in use keeps its rows, but a turn settled before the retention window
    /// loses its runs' evidence: what the agent read must not outlive the window because the
    /// conversation stayed active.
    /// </summary>
    [Fact]
    public async Task SweepAsync_ActiveConversation_DropsTheEvidenceOfTurnsOlderThanTheWindowOnly()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn old = await AddTurnAsync(conversation, 1, MODEL);
        _ = await RunAsync(old);
        AgentConversationTurn recent = await AddTurnAsync(conversation, 2, MODEL);
        _ = await RunAsync(recent);
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            AgentConversationTurn row = await context.AgentConversationTurns.SingleAsync(turn => turn.Id == old.Id, TestContext.Current.CancellationToken);
            row.CompletedAt = DateTime.UtcNow.AddDays(-8);
            row.ActivityJson = STEP_LABELS;
            (await context.AgentConversationTurns.SingleAsync(turn => turn.Id == recent.Id, TestContext.Current.CancellationToken)).ActivityJson = STEP_LABELS;
            _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        int deleted = await Reaper.SweepAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, deleted);
        using IServiceScope after = _provider.CreateScope();
        UserDataDbContext remaining = after.ServiceProvider.GetRequiredService<UserDataDbContext>();
        List<string> runs = await remaining.AgentRunTraceFiles.Select(static row => row.RunExecutionId).Distinct().ToListAsync(TestContext.Current.CancellationToken);
        string oldRun = AgentRunIds.ForConversationTurn(conversation.Purpose, conversation.Id, 1, AgentRunIds.FIRST_PASS);
        string recentRun = AgentRunIds.ForConversationTurn(conversation.Purpose, conversation.Id, 2, AgentRunIds.FIRST_PASS);
        Assert.DoesNotContain(oldRun, runs);
        Assert.Contains(recentRun, runs);
        Assert.Equal(2, await remaining.AgentConversationTurns.CountAsync(TestContext.Current.CancellationToken));
        Assert.Null((await remaining.AgentConversations.SingleAsync(TestContext.Current.CancellationToken)).EndedAt);
        Assert.Null((await remaining.AgentConversationTurns.SingleAsync(turn => turn.Id == old.Id, TestContext.Current.CancellationToken)).ActivityJson);
        Assert.Equal(STEP_LABELS, (await remaining.AgentConversationTurns.SingleAsync(turn => turn.Id == recent.Id, TestContext.Current.CancellationToken)).ActivityJson);
        Assert.NotNull((await remaining.AgentConversationTurns.SingleAsync(turn => turn.Id == old.Id, TestContext.Current.CancellationToken)).AnswerMarkdown);
    }

    /// <summary>
    /// A conversation idle past its window but holding a turn in flight, which is how a message
    /// sent at the moment of the sweep looks, is neither ended nor deleted.
    /// </summary>
    [Fact]
    public async Task SweepAsync_IdleConversationWithATurnInFlight_IsLeftLive()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        _ = await AddTurnAsync(conversation, 1, MODEL);
        _ = await AgeAsync(conversation.Id);

        int deleted = await Reaper.SweepAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, deleted);
        using IServiceScope scope = _provider.CreateScope();
        AgentConversation row = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>()
            .AgentConversations.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Null(row.EndedAt);
    }

    [Fact]
    public async Task SweepAsync_TellsTheConsumerBeforeItDeletesAConversation_AndAFaultThereDoesNotHoldItBack()
    {
        AgentConversation idle = await SeedConversationAsync(MODEL);
        _ = await RunAsync(await AddTurnAsync(idle, 1, MODEL));
        _ = await AgeAsync(idle.Id);

        int deleted = await Reaper.SweepAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, deleted);
        Assert.Equal([idle.Id, ConversationTestConsumer.LEFTOVERS], _dropped);
    }

    /// <summary>
    /// A bundle whose bytes cannot be deleted does not hold back its conversation: the rows go,
    /// and the byte delete is left to the storage's own retry.
    /// </summary>
    [Fact]
    public async Task SweepAsync_BundleBytesDeleteFails_StillDeletesTheConversation()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        _ = await RunAsync(await AddTurnAsync(conversation, 1, MODEL));
        string bundleKey = await AgeAsync(conversation.Id);
        _storage.RefuseDeletes = true;

        int deleted = await Reaper.SweepAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, deleted);
        using (IServiceScope scope = _provider.CreateScope())
        {
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            Assert.False(await context.AgentConversations.AnyAsync(TestContext.Current.CancellationToken));
            Assert.False(await context.AgentRunSessionBundles.AnyAsync(TestContext.Current.CancellationToken));
        }

        Assert.NotNull(_storage.GetTestFile(ORG_ID, StorageCategories.AgentSessionBundles, bundleKey));
    }

    /// <summary>
    /// Startup recovery settles only this host's turns: one with a run id, and one that started
    /// but had not reported a run id yet, whose first-pass run id is cancelled instead. The
    /// teardown's spend is recorded. Another host's turn and a waiting turn are left alone.
    /// </summary>
    [Fact]
    public async Task AbandonInFlightTurnsAsync_SettlesOnlyThisHostsTurns_AndBillsTheTeardown()
    {
        RuntimeReportsCancelledRuns();
        AgentConversation first = await SeedConversationAsync(MODEL);
        AgentConversation second = await SeedConversationAsync(MODEL);
        AgentConversation third = await SeedConversationAsync(MODEL);
        AgentConversationTurn running = await AddTurnAsync(first, 1, MODEL);
        AgentConversationTurn waiting = await AddTurnAsync(first, 2, MODEL);
        AgentConversationTurn starting = await AddTurnAsync(second, 1, MODEL);
        AgentConversationTurn elsewhere = await AddTurnAsync(third, 1, MODEL);
        await DispatchAsync(running.Id, ThisHost, $"{PURPOSE}-{first.Id}-t1", DateTime.UtcNow);
        await DispatchAsync(starting.Id, ThisHost, runId: null, DateTime.UtcNow);
        await DispatchAsync(elsewhere.Id, OTHER_HOST, $"{PURPOSE}-{third.Id}-t1", DateTime.UtcNow);

        int abandoned = await Reaper.AbandonInFlightTurnsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, abandoned);
        Assert.Contains($"{PURPOSE}-{first.Id}-t1", _client.CancelledExecutionIds);
        Assert.Contains($"{PURPOSE}-{second.Id}-t1", _client.CancelledExecutionIds);
        Assert.DoesNotContain($"{PURPOSE}-{third.Id}-t1", _client.CancelledExecutionIds);
        AgentConversationTurn settled = await ReadTurnAsync(running.Id);
        Assert.Equal(AgentConversationTurnStatus.Cancelled, settled.Status);
        Assert.Equal(TEARDOWN_COST, settled.CostUsd);
        Assert.Equal(AgentConversationTurnStatus.Queued, (await ReadTurnAsync(waiting.Id)).Status);
        Assert.Equal(AgentConversationTurnStatus.Running, (await ReadTurnAsync(elsewhere.Id)).Status);

        using IServiceScope scope = _provider.CreateScope();
        List<TokenUsage> billed = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().TokenUsages
            .Include(static row => row.Components)
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2 * TEARDOWN_COST, billed.SelectMany(static row => row.Components).Sum(static c => c.Cost));
    }

    /// <summary>
    /// A turn still in flight long past its deadline is failed whatever host ran it, its run
    /// cancelled and its spend recorded. A turn inside its deadline is left running.
    /// </summary>
    [Fact]
    public async Task SettleOverdueTurnsAsync_FailsTurnsPastTheirDeadline_OnAnyHost()
    {
        RuntimeReportsCancelledRuns();
        AgentConversation stale = await SeedConversationAsync(MODEL);
        AgentConversation fresh = await SeedConversationAsync(MODEL);
        AgentConversationTurn overdue = await AddTurnAsync(stale, 1, MODEL);
        AgentConversationTurn current = await AddTurnAsync(fresh, 1, MODEL);
        await DispatchAsync(overdue.Id, OTHER_HOST, $"{PURPOSE}-{stale.Id}-t1", DateTime.UtcNow.AddHours(-2));
        await DispatchAsync(current.Id, OTHER_HOST, $"{PURPOSE}-{fresh.Id}-t1", DateTime.UtcNow);

        int settled = await Reaper.SettleOverdueTurnsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, settled);
        AgentConversationTurn failed = await ReadTurnAsync(overdue.Id);
        Assert.Equal(AgentConversationTurnStatus.Failed, failed.Status);
        Assert.Equal(AgentConversationTurnErrors.OVERDUE, failed.Error);
        Assert.Null(failed.LimitReached);
        Assert.Equal(TEARDOWN_COST, failed.CostUsd);
        Assert.Contains($"{PURPOSE}-{stale.Id}-t1", _client.CancelledExecutionIds);
        Assert.Equal(AgentConversationTurnStatus.Running, (await ReadTurnAsync(current.Id)).Status);
    }

    /// <summary>The database itself refuses a bundle row with no owner.</summary>
    [Fact]
    public async Task SessionBundleRow_WithNeitherABlockNorAConversation_IsRefusedByTheDatabase()
    {
        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = context.AgentRunSessionBundles.Add(new AgentRunSessionBundle
        {
            OrganizationId = ORG_ID,
            Round = 1,
            RunExecutionId = "run-orphan",
            Sha256 = new string('a', 64),
            StorageProvider = "Database",
            StorageKey = "key",
        });

        DbUpdateException refused = await Assert.ThrowsAsync<DbUpdateException>(
            () => context.SaveChangesAsync(TestContext.Current.CancellationToken));
        Assert.Contains("CHECK", refused.InnerException?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private IAgentConversationReaper Reaper => _provider.GetRequiredService<IAgentConversationReaper>();

    /// <summary>
    /// The consumer sends the agent on within the same turn: the second round continues the first
    /// round's session with the consumer's message, the turn answers with the last round, and the
    /// spend of both rounds lands on the one turn.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_ReviewAsksForAnotherRound_ContinuesTheSessionWithinTheSameTurn()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        var reviewed = new List<AgentConversationRound>();

        AgentConversationTurnOutcome outcome = await RunAsync(turn, resume: true, (round, _) =>
        {
            reviewed.Add(round);
            return Task.FromResult(round.Round == 1
                ? AgentConversationRoundReview.Continue(GATE_MESSAGE)
                : AgentConversationRoundReview.Finish);
        });

        string secondRun = $"{PURPOSE}-{conversation.Id}-t1-p2";
        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Equal($"answer of {secondRun}", outcome.AnswerMarkdown);
        Assert.Equal(2 * COST_PER_RUN, outcome.CostUsd);

        Assert.Equal(2, _client.StartRequests.Count);
        AgentRunStartRequest second = _client.StartRequests[1];
        Assert.Equal(secondRun, second.ExecutionId);
        Assert.Equal(GATE_MESSAGE, second.Prompt);
        Assert.NotNull(second.Continuation);
        Assert.Equal("notes.md", Assert.Single(second.Continuation.OutFiles).Path);

        Assert.Equal([1, 2], reviewed.Select(static round => round.Round));
        Assert.Equal("notes.md", Assert.Single(reviewed[0].OutFiles).Path);
        Assert.False(reviewed[0].IsLastRound);

        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        AgentConversationTurn settled = await context.AgentConversationTurns.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, settled.RunCount);
        Assert.Equal(secondRun, settled.RunExecutionId);
        Assert.Equal(2 * COST_PER_RUN, settled.CostUsd);
        Assert.Equal(2 * COST_PER_RUN, (await SpendRecordAsync(context)).Components.Single().Cost);
        AgentRunSessionBundle kept = await context.AgentRunSessionBundles.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(secondRun, kept.RunExecutionId);
    }

    /// <summary>
    /// Without resumed sessions a further round starts fresh: the turn's message with the
    /// consumer's message after it, and no session bundle is fetched.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_ReviewAsksForAnotherRound_WithoutResumedSessions_StartsTheRoundFresh()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);

        var attempt = new AgentRunDocument("previous-attempt.json", Encoding.UTF8.GetBytes("{}"), "application/json");
        AgentConversationTurnOutcome outcome = await RunAsync(turn, resume: false, (round, _) =>
            Task.FromResult(round.Round == 1 ? AgentConversationRoundReview.Continue(GATE_MESSAGE, [attempt]) : AgentConversationRoundReview.Finish));

        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Empty(_client.StartRequests[0].Documents);
        AgentRunStartRequest second = _client.StartRequests[1];
        Assert.Null(second.Continuation);
        Assert.Equal("previous-attempt.json", Assert.Single(second.Documents).Name);
        Assert.StartsWith(turn.UserMessage, second.Prompt, StringComparison.Ordinal);
        Assert.EndsWith(GATE_MESSAGE, second.Prompt, StringComparison.Ordinal);
        Assert.Empty(_client.CheckpointFetchedExecutionIds);
    }

    [Fact]
    public async Task RunTurnAsync_ReviewThatAlwaysContinues_StopsAtTheRoundCap_AndSaysTheLastRoundIsLast()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        var reviewed = new List<AgentConversationRound>();

        _ = await RunAsync(turn, resume: true, (round, _) =>
        {
            reviewed.Add(round);
            return Task.FromResult(AgentConversationRoundReview.Continue(GATE_MESSAGE));
        });

        Assert.Equal(3, _client.StartRequests.Count);
        Assert.Equal([false, false, true], reviewed.Select(static round => round.IsLastRound));
    }

    /// <summary>
    /// A stop recorded while the round was being reviewed, as when the turn runs on another host
    /// and the stop could cancel only the round's finished run, starts no further round.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_StopRequestedBeforeTheNextRound_StartsNoFurtherRound()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);

        AgentConversationTurnOutcome outcome = await RunAsync(turn, resume: true, async (round, token) =>
        {
            using IServiceScope scope = _provider.CreateScope();
            _ = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().AgentConversationTurns
                .Where(row => row.Id == turn.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.StopRequestedAt, DateTime.UtcNow), token);
            return AgentConversationRoundReview.Continue(GATE_MESSAGE);
        });

        _ = Assert.Single(_client.StartRequests);
        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Empty(_unfinished);
    }

    /// <summary>
    /// A stop that reaches the next round's run from another host ends that run Cancelled; the turn
    /// keeps the answer of the round that completed, as a stop between rounds does.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_LaterRoundCancelledFromAnotherHost_KeepsThePreviousRoundsAnswer()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        string secondRun = $"{PURPOSE}-{conversation.Id}-t1-p2";
        Func<string, ErrorOr<AgentRunMonitor>> succeed = _client.OnGetRun!;
        _client.OnGetRun = id => id == secondRun
            ? new AgentRunMonitor { ExecutionId = id, Status = AgentRunStatus.Cancelled, EstimatedCostUsd = COST_PER_RUN }
            : succeed(id);

        AgentConversationTurnOutcome outcome = await RunAsync(turn, resume: true, (round, _) =>
            Task.FromResult(AgentConversationRoundReview.Continue(GATE_MESSAGE)));

        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Equal($"answer of {PURPOSE}-{conversation.Id}-t1", outcome.AnswerMarkdown);
        Assert.Equal(2 * COST_PER_RUN, outcome.CostUsd);
        Assert.Equal(AgentConversationTurnStatus.Completed, (await ReadTurnAsync(turn.Id)).Status);
        Assert.Empty(_unfinished);
    }

    /// <summary>
    /// A stop on the host that runs the turn cancels its token during the next round; the turn keeps
    /// the answer of the round that completed and bills both runs, as a stop from another host does.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_LaterRoundStoppedOnThisHost_KeepsThePreviousRoundsAnswer()
    {
        using var stop = new CancellationTokenSource();
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        string secondRun = $"{PURPOSE}-{conversation.Id}-t1-p2";
        Func<string, ErrorOr<AgentRunMonitor>> succeed = _client.OnGetRun!;
        _client.OnGetRun = id =>
        {
            if (id != secondRun)
            {
                return succeed(id);
            }

            if (stop.IsCancellationRequested)
            {
                return new AgentRunMonitor { ExecutionId = id, Status = AgentRunStatus.Cancelled, EstimatedCostUsd = COST_PER_RUN };
            }

            stop.Cancel();
            return Running(id);
        };
        _client.OnCancelRun = id => new AgentRunMonitor { ExecutionId = id, Status = AgentRunStatus.Cancelled, EstimatedCostUsd = COST_PER_RUN };

        AgentConversationTurnOutcome outcome = await _provider.GetRequiredService<IAgentConversationRunner>().RunTurnAsync(
            Request(turn) with { ResumeSession = true, MaxRounds = 3, ReviewRound = (round, _) => Task.FromResult(AgentConversationRoundReview.Continue(GATE_MESSAGE)) },
            stop.Token);

        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Equal($"answer of {PURPOSE}-{conversation.Id}-t1", outcome.AnswerMarkdown);
        AgentConversationTurn settled = await ReadTurnAsync(turn.Id);
        Assert.Equal(AgentConversationTurnStatus.Completed, settled.Status);
        Assert.Equal(2 * COST_PER_RUN, settled.CostUsd);
        Assert.Empty(_unfinished);
    }

    [Fact]
    public async Task RunTurnAsync_LessThanTheMinimumBudgetLeft_MakesItTheLastRound()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        AgentConversationRound? reviewed = null;

        _ = await _provider.GetRequiredService<IAgentConversationRunner>().RunTurnAsync(
            Request(turn) with
            {
                Limits = new AgentMessageLimits(COST_PER_RUN + 0.02m, TimeSpan.FromMinutes(15), TimeSpan.Zero, Effort: null),
                MaxRounds = 3,
                ReviewRound = (round, _) =>
                {
                    reviewed = round;
                    return Task.FromResult(AgentConversationRoundReview.Continue(GATE_MESSAGE));
                },
            },
            TestContext.Current.CancellationToken);

        _ = Assert.Single(_client.StartRequests);
        Assert.True(reviewed!.IsLastRound);
    }

    [Theory]
    [InlineData(AgentRunSubtypes.ERRORED_RESULT)]
    [InlineData(AgentRunSubtypes.MODEL_REFUSAL)]
    public async Task RunTurnAsync_LaterRoundFails_TheTurnKeepsThePreviousRoundsAnswer(string subtype)
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        string secondRun = $"{PURPOSE}-{conversation.Id}-t1-p2";
        Func<string, ErrorOr<AgentRunMonitor>> succeed = _client.OnGetRun!;
        _client.OnGetRun = id => id == secondRun
            ? new AgentRunMonitor
            {
                ExecutionId = id,
                Status = AgentRunStatus.Failed,
                EstimatedCostUsd = COST_PER_RUN,
                Error = new AgentRunError(subtype),
            }
            : succeed(id);

        AgentConversationTurnOutcome outcome = await RunAsync(turn, resume: true, (round, _) =>
            Task.FromResult(AgentConversationRoundReview.Continue(GATE_MESSAGE)));

        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Equal($"answer of {PURPOSE}-{conversation.Id}-t1", outcome.AnswerMarkdown);
        Assert.Equal(2 * COST_PER_RUN, outcome.CostUsd);
    }

    [Theory]
    [InlineData(true, "return")]
    [InlineData(false, "settle")]
    public async Task RunTurnAsync_LaterRound_ReturnsToTheReviewedState_OnlyWhenItIsLost(bool lost, string last)
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        if (lost)
        {
            FailTheSecondRun(conversation);
        }

        List<string> calls = [];
        AgentConversationTurnOutcome outcome = await _provider.GetRequiredService<IAgentConversationRunner>().RunTurnAsync(
            Request(turn) with
            {
                MaxRounds = 2,
                ReviewRound = (round, _) => Task.FromResult(round.IsLastRound ? AgentConversationRoundReview.Finish : AgentConversationRoundReview.Continue(GATE_MESSAGE)),
                ReturnToReviewed = _ =>
                {
                    calls.Add("return");
                    return Task.CompletedTask;
                },
                SettleAnswer = (answer, _) =>
                {
                    calls.Add("settle");
                    return Task.FromResult(answer);
                },
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Equal(["settle", last], calls);
    }

    [Fact]
    public async Task RunTurnAsync_StoppedDuringAReview_ReviewsThatRoundAgainAsTheLast()
    {
        using var stop = new CancellationTokenSource();
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        List<(int Round, bool Last, bool Stopped)> reviews = [];

        AgentConversationTurnOutcome outcome = await _provider.GetRequiredService<IAgentConversationRunner>().RunTurnAsync(
            Request(turn) with
            {
                MaxRounds = 3,
                ReviewRound = (round, token) =>
                {
                    if (reviews.Count == 0)
                    {
                        stop.Cancel();
                    }

                    reviews.Add((round.Round, round.IsLastRound, token.IsCancellationRequested));
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(AgentConversationRoundReview.Continue(GATE_MESSAGE));
                },
                ReturnToReviewed = _ => throw new InvalidOperationException("No later round was lost."),
            },
            stop.Token);

        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Equal([(1, false, true), (1, true, false)], reviews);
        _ = Assert.Single(_client.StartRequests);
        Assert.Empty(_unfinished);
    }

    /// <summary>The turn keeps the first round's answer, so the consumer cannot count on the return: what it stored with its own state has to say that the later round was lost.</summary>
    [Fact]
    public async Task RunTurnAsync_ReturnToTheReviewedStateFails_KeepsTheReviewedRoundsAnswer_WithEveryRunBilled()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        FailTheSecondRun(conversation);

        AgentConversationTurnOutcome outcome = await _provider.GetRequiredService<IAgentConversationRunner>().RunTurnAsync(
            Request(turn) with
            {
                MaxRounds = 3,
                ReviewRound = (_, _) => Task.FromResult(AgentConversationRoundReview.Continue(GATE_MESSAGE)),
                ReturnToReviewed = _ => throw new InvalidOperationException("The database is away."),
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Equal($"answer of {PURPOSE}-{conversation.Id}-t1", outcome.AnswerMarkdown);
        Assert.Equal(2 * COST_PER_RUN, outcome.CostUsd);
        Assert.Empty(_unfinished);
    }

    private void FailTheSecondRun(AgentConversation conversation)
    {
        string secondRun = $"{PURPOSE}-{conversation.Id}-t1-p2";
        Func<string, ErrorOr<AgentRunMonitor>> succeed = _client.OnGetRun!;
        _client.OnGetRun = id => id == secondRun
            ? new AgentRunMonitor { ExecutionId = id, Status = AgentRunStatus.Failed, EstimatedCostUsd = COST_PER_RUN, Error = new AgentRunError(AgentRunSubtypes.ERRORED_RESULT) }
            : succeed(id);
    }

    /// <summary>
    /// The host dies during the second round. Recovery adds that run's cost to the first round's,
    /// bills the sum once and keeps the first round's settled answer. The dead host's runner, still
    /// waiting here, changes nothing when it ends later.
    /// </summary>
    [Fact]
    public async Task AbandonInFlightTurnsAsync_HostDiedInTheSecondRound_CountsBothRoundsAndKeepsTheFirstAnswer()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        await DispatchAsync(turn.Id, ThisHost, runId: null, DateTime.UtcNow);
        string secondRun = $"{PURPOSE}-{conversation.Id}-t1-p2";
        Task secondRunWatched = RuntimeKeepsRunning(secondRun);
        using var hostStops = new CancellationTokenSource();

        Task<AgentConversationTurnOutcome> dying = _provider.GetRequiredService<IAgentConversationRunner>().RunTurnAsync(
            Request(turn) with
            {
                MaxRounds = 3,
                ReviewRound = (_, _) => Task.FromResult(AgentConversationRoundReview.Continue(GATE_MESSAGE)),
                SettleAnswer = (answer, _) => Task.FromResult(SETTLED_MARK + answer),
            },
            hostStops.Token);
        await WithinAsync(secondRunWatched);
        AgentConversationTurn inFlight = await ReadTurnAsync(turn.Id);
        int settled = await Reaper.AbandonInFlightTurnsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(COST_PER_RUN, inFlight.CostUsd);
        Assert.Equal(1, settled);
        await AssertRecoveredAsync();
        await hostStops.CancelAsync();
        _ = await dying;
        await AssertRecoveredAsync();

        async Task AssertRecoveredAsync()
        {
            AgentConversationTurn recovered = await ReadTurnAsync(turn.Id);
            Assert.Equal(AgentConversationTurnStatus.Completed, recovered.Status);
            Assert.Equal($"{SETTLED_MARK}answer of {PURPOSE}-{conversation.Id}-t1", recovered.AnswerMarkdown);
            Assert.Null(recovered.Error);
            Assert.Equal(COST_PER_RUN + TEARDOWN_COST, recovered.CostUsd);
            Assert.Equal(COST_PER_RUN + TEARDOWN_COST, await BilledAsync());
            Assert.Empty(_unfinished);
        }
    }

    /// <summary>A retry's earlier run is counted too, though the turn has no answer to keep.</summary>
    [Fact]
    public async Task AbandonInFlightTurnsAsync_HostDiedDuringARetry_CountsTheRunBeforeIt()
    {
        _runtimeSettings.MaxRunPasses = 2;
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        await DispatchAsync(turn.Id, ThisHost, runId: null, DateTime.UtcNow);
        FirstRunFails(conversation, AgentRunSubtypes.RUNTIME_SHUTDOWN, COST_PER_RUN);
        Task retryWatched = RuntimeKeepsRunning($"{PURPOSE}-{conversation.Id}-t1-p2");
        using var hostStops = new CancellationTokenSource();

        Task<AgentConversationTurnOutcome> dying = _provider.GetRequiredService<IAgentConversationRunner>()
            .RunTurnAsync(Request(turn), hostStops.Token);
        await WithinAsync(retryWatched);
        _ = await Reaper.AbandonInFlightTurnsAsync(TestContext.Current.CancellationToken);

        AgentConversationTurn recovered = await ReadTurnAsync(turn.Id);
        Assert.Equal(AgentConversationTurnStatus.Cancelled, recovered.Status);
        Assert.Null(recovered.AnswerMarkdown);
        Assert.Equal(COST_PER_RUN + TEARDOWN_COST, recovered.CostUsd);
        Assert.Equal(COST_PER_RUN + TEARDOWN_COST, await BilledAsync());
        await hostStops.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dying);
    }

    /// <summary>
    /// The host dies while the first round is reviewed: its run has ended and its cost is on the
    /// turn, so recovery does not count it twice. It asks the runtime only for the next run, which
    /// may have started unrecorded; one the runtime does not know costs nothing.
    /// </summary>
    [Fact]
    public async Task AbandonInFlightTurnsAsync_HostDiedBetweenTwoRounds_CountsTheEndedRunOnce()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        await DispatchAsync(turn.Id, ThisHost, runId: null, DateTime.UtcNow);
        var reviewing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var review = new TaskCompletionSource<AgentConversationRoundReview>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<AgentConversationTurnOutcome> dying = RunAsync(turn, resume: true, (_, _) =>
        {
            _ = reviewing.TrySetResult();
            return review.Task;
        });
        await WithinAsync(reviewing.Task);
        string nextRun = $"{PURPOSE}-{conversation.Id}-t1-p2";
        RuntimeDoesNotKnow(nextRun);
        _ = await Reaper.AbandonInFlightTurnsAsync(TestContext.Current.CancellationToken);

        AgentConversationTurn recovered = await ReadTurnAsync(turn.Id);
        Assert.Equal(AgentConversationTurnStatus.Cancelled, recovered.Status);
        Assert.Equal(COST_PER_RUN, recovered.CostUsd);
        Assert.Equal($"{PURPOSE}-{conversation.Id}-t1", recovered.RunExecutionId);
        Assert.Equal(1, recovered.RunCount);
        Assert.Equal([nextRun], _client.CancelledExecutionIds);
        Assert.Equal(COST_PER_RUN, await BilledAsync());
        review.SetResult(AgentConversationRoundReview.Finish);
        _ = await dying;
        Assert.Equal(COST_PER_RUN, await BilledAsync());
    }

    /// <summary>The runtime took the next run, but the host died before it recorded the run's id.</summary>
    [Fact]
    public async Task AbandonInFlightTurnsAsync_HostDiedBeforeItRecordedTheNextRun_StopsAndCountsThatRun()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        await DispatchAsync(turn.Id, ThisHost, runId: null, DateTime.UtcNow);
        SetTurn(turn.Id, BetweenRunsWithAnAnswer);
        RuntimeReportsCancelledRuns();

        _ = await Reaper.AbandonInFlightTurnsAsync(TestContext.Current.CancellationToken);

        string nextRun = $"{PURPOSE}-{conversation.Id}-t1-p2";
        AgentConversationTurn recovered = await ReadTurnAsync(turn.Id);
        Assert.Equal([nextRun], _client.CancelledExecutionIds);
        Assert.Equal(AgentConversationTurnStatus.Completed, recovered.Status);
        Assert.Equal(SETTLED_MARK, recovered.AnswerMarkdown);
        Assert.Equal(COST_PER_RUN + TEARDOWN_COST, recovered.CostUsd);
        Assert.Equal(COST_PER_RUN + TEARDOWN_COST, await BilledAsync());
        Assert.Equal(nextRun, recovered.RunExecutionId);
        Assert.Equal(2, recovered.RunCount);
    }

    /// <summary>
    /// Another host stops the turn after its first run ended and while its next run, a retry or a
    /// further round, is starting. The stop is accepted, so the next run must not finish.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunTurnAsync_StoppedFromAnotherHostWhileTheNextRunStarts_CancelsThatRun(bool retry)
    {
        _runtimeSettings.MaxRunPasses = 2;
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        await DispatchAsync(turn.Id, OTHER_HOST, runId: null, DateTime.UtcNow);
        string firstRun = $"{PURPOSE}-{conversation.Id}-t1";
        string nextRun = firstRun + "-p2";
        if (retry)
        {
            FirstRunFails(conversation, AgentRunSubtypes.RUNTIME_SHUTDOWN, COST_PER_RUN);
        }

        CancelledRunsEndCancelled();
        ErrorOr<Success>? stop = null;
        _client.OnStartRun = request =>
        {
            if (request.ExecutionId == nextRun)
            {
                stop = StopNow(turn.Id);
            }

            return Running(request.ExecutionId);
        };

        AgentConversationTurnOutcome outcome = await RunAsync(turn, resume: true, (round, _) => Task.FromResult(round.Round == 1
            ? AgentConversationRoundReview.Continue(GATE_MESSAGE)
            : AgentConversationRoundReview.Finish));

        Assert.False(stop!.Value.IsError);
        Assert.Equal([nextRun], _client.CancelledExecutionIds);
        Assert.Equal(COST_PER_RUN + TEARDOWN_COST, outcome.CostUsd);
        Assert.Equal(retry ? AgentConversationTurnStatus.Cancelled : AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Equal(retry ? null : $"answer of {firstRun}", outcome.AnswerMarkdown);
    }

    /// <summary>
    /// The other host records its next run after the stop read the turn and before the stop is
    /// written, so that host sees no stop: the stop finds the run itself.
    /// </summary>
    [Fact]
    public async Task CancelAsync_TheNextRunIsRecordedWhileTheStopIsWritten_CancelsThatRun()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        await DispatchAsync(turn.Id, OTHER_HOST, runId: null, DateTime.UtcNow);
        SetTurn(turn.Id, BetweenRunsWithAnAnswer);
        RuntimeReportsCancelledRuns();
        string nextRun = $"{PURPOSE}-{conversation.Id}-t1-p2";
        _beforeStop.Act = () => SetTurn(turn.Id, row =>
        {
            row.RunExecutionId = nextRun;
            row.RunCount = 2;
        });

        ErrorOr<Success> stopped = StopNow(turn.Id);

        Assert.False(stopped.IsError);
        Assert.Equal([nextRun], _client.CancelledExecutionIds);
    }

    /// <summary>The turn's job ends before its runner can settle the turn: what the row holds is billed and kept.</summary>
    [Fact]
    public async Task TurnJob_SettlesATurnItsRunnerDidNot_BillsItsEndedRunsAndKeepsTheAnswer()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        await DispatchAsync(turn.Id, ThisHost, runId: null, DateTime.UtcNow);
        SetTurn(turn.Id, BetweenRunsWithAnAnswer);
        RuntimeDoesNotKnow($"{PURPOSE}-{conversation.Id}-t1-p2");
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();

        using IServiceScope scope = _provider.CreateScope();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => scope.ServiceProvider.GetRequiredService<AgentConversationTurnJob>().RunAsync(turn.Id, stopped.Token));

        AgentConversationTurn settled = await ReadTurnAsync(turn.Id);
        Assert.Equal(AgentConversationTurnStatus.Completed, settled.Status);
        Assert.Equal(SETTLED_MARK, settled.AnswerMarkdown);
        Assert.Null(settled.Error);
        Assert.Equal(COST_PER_RUN, settled.CostUsd);
        Assert.Equal(COST_PER_RUN, await BilledAsync());
    }

    [Fact]
    public async Task RunTurnAsync_AFaultInALaterRound_KeepsTheFirstRoundsAnswer()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);

        AgentConversationTurnOutcome outcome = await RunAsync(turn, resume: true, (round, _) => round.Round == 1
            ? Task.FromResult(AgentConversationRoundReview.Continue(GATE_MESSAGE))
            : throw new InvalidOperationException("The review of the second round broke."));

        AgentConversationTurn settled = await ReadTurnAsync(turn.Id);
        Assert.Equal(AgentConversationTurnStatus.Completed, settled.Status);
        Assert.Equal($"answer of {PURPOSE}-{conversation.Id}-t1", settled.AnswerMarkdown);
        Assert.Null(settled.Error);
        Assert.Equal(2 * COST_PER_RUN, settled.CostUsd);
        Assert.Equal(2 * COST_PER_RUN, await BilledAsync());
        Assert.Empty(_unfinished);
        Assert.Equal(settled.Status, outcome.Status);
        Assert.Equal(settled.AnswerMarkdown, outcome.AnswerMarkdown);
    }

    /// <summary>A round that only asked for something is no answer to complete the message with; its cost still counts.</summary>
    [Fact]
    public async Task RunTurnAsync_AFaultAfterAnInterimRound_FailsAndCountsBothRounds()
    {
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);

        AgentConversationTurnOutcome outcome = await RunAsync(turn, resume: true, (round, _) => round.Round == 1
            ? Task.FromResult(AgentConversationRoundReview.Continue(GATE_MESSAGE) with { AnswerIsInterim = true })
            : throw new InvalidOperationException("The review of the second round broke."));

        AgentConversationTurn settled = await ReadTurnAsync(turn.Id);
        Assert.Equal(AgentConversationTurnStatus.Failed, outcome.Status);
        Assert.Equal(AgentConversationTurnStatus.Failed, settled.Status);
        Assert.Null(settled.AnswerMarkdown);
        Assert.Equal(2 * COST_PER_RUN, settled.CostUsd);
        Assert.Equal(2 * COST_PER_RUN, await BilledAsync());
    }

    [Fact]
    public async Task RunTurnAsync_ARetryAfterPartialSpending_GetsOnlyWhatIsLeft()
    {
        _runtimeSettings.MaxRunPasses = 3;
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        FirstRunFails(conversation, AgentRunSubtypes.RUNTIME_SHUTDOWN, 2.5m);

        AgentConversationTurnOutcome outcome = await _provider.GetRequiredService<IAgentConversationRunner>().RunTurnAsync(
            Request(turn) with { Limits = new AgentMessageLimits(3m, TimeSpan.FromMinutes(10), TimeSpan.Zero, Effort: null) },
            TestContext.Current.CancellationToken);

        Assert.Equal(AgentConversationTurnStatus.Completed, outcome.Status);
        Assert.Equal([3m, 0.5m], _client.StartRequests.Select(static request => request.MaxBudgetUsd));
        Assert.True(_client.StartRequests[1].DeadlineMs <= _client.StartRequests[0].DeadlineMs);
    }

    [Fact]
    public async Task RunTurnAsync_LessThanTheMinimumBudgetLeftAfterAFailedRun_BuysNoRetry()
    {
        _runtimeSettings.MaxRunPasses = 3;
        AgentConversation conversation = await SeedConversationAsync(MODEL);
        AgentConversationTurn turn = await AddTurnAsync(conversation, 1, MODEL);
        FirstRunFails(conversation, AgentRunSubtypes.RUNTIME_SHUTDOWN, 2.97m);

        AgentConversationTurnOutcome outcome = await _provider.GetRequiredService<IAgentConversationRunner>().RunTurnAsync(
            Request(turn) with { Limits = new AgentMessageLimits(3m, TimeSpan.FromMinutes(10), TimeSpan.Zero, Effort: null) },
            TestContext.Current.CancellationToken);

        _ = Assert.Single(_client.StartRequests);
        Assert.Equal(AgentConversationTurnStatus.Failed, outcome.Status);
        Assert.Equal(2.97m, outcome.CostUsd);
    }

    /// <summary>The turn's first run fails with <paramref name="subtype"/> after spending <paramref name="cost"/>; later runs behave as before.</summary>
    private void FirstRunFails(AgentConversation conversation, string subtype, decimal cost)
    {
        string firstRun = $"{PURPOSE}-{conversation.Id}-t1";
        Func<string, ErrorOr<AgentRunMonitor>> others = _client.OnGetRun!;
        _client.OnGetRun = id => id == firstRun
            ? new AgentRunMonitor { ExecutionId = id, Status = AgentRunStatus.Failed, EstimatedCostUsd = cost, Error = new AgentRunError(subtype) }
            : others(id);
    }

    /// <summary>
    /// Run <paramref name="runId"/> keeps working until it is cancelled, and is polled only once, so
    /// its watcher sits idle like a dead host's. The task ends at that poll.
    /// </summary>
    private Task RuntimeKeepsRunning(string runId)
    {
        var watched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<string, ErrorOr<AgentRunMonitor>> others = _client.OnGetRun!;
        bool cancelled = false;
        AgentRunMonitor Cancelled()
        {
            return new AgentRunMonitor { ExecutionId = runId, Status = AgentRunStatus.Cancelled, EstimatedCostUsd = TEARDOWN_COST };
        }

        _client.OnGetRun = id =>
        {
            if (id != runId)
            {
                return others(id);
            }

            if (cancelled)
            {
                return Cancelled();
            }

            _ = watched.TrySetResult();
            return Running(id) with { PollInterval = TimeSpan.FromMinutes(20) };
        };
        _client.OnCancelRun = _ =>
        {
            cancelled = true;
            return Cancelled();
        };
        return watched.Task;
    }

    private static void BetweenRunsWithAnAnswer(AgentConversationTurn row)
    {
        row.Status = AgentConversationTurnStatus.Running;
        row.RunCount = 1;
        row.CostUsd = COST_PER_RUN;
        row.AnswerMarkdown = SETTLED_MARK;
    }

    private void SetTurn(string turnId, Action<AgentConversationTurn> change)
    {
        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        change(context.AgentConversationTurns.Single(row => row.Id == turnId));
        _ = context.SaveChanges();
    }

    private void RuntimeDoesNotKnow(string runId)
    {
        Func<string, ErrorOr<AgentRunMonitor>> others = _client.OnGetRun!;
        Error unknown = Error.NotFound(AgentRunLifecycleErrors.NOT_FOUND, "unknown run");
        _client.OnGetRun = id => id == runId ? unknown : others(id);
        _client.OnCancelRun = _ => unknown;
    }

    /// <summary>A cancelled run ends Cancelled; every other run behaves as before.</summary>
    private void CancelledRunsEndCancelled()
    {
        Func<string, ErrorOr<AgentRunMonitor>> others = _client.OnGetRun!;
        _client.OnCancelRun = Cancelled;
        _client.OnGetRun = id => _client.CancelledExecutionIds.Contains(id) ? Cancelled(id) : others(id);

        static ErrorOr<AgentRunMonitor> Cancelled(string id)
        {
            return new AgentRunMonitor { ExecutionId = id, Status = AgentRunStatus.Cancelled, EstimatedCostUsd = TEARDOWN_COST };
        }
    }

    /// <summary>Stops the turn as its sender, from this host, inside a synchronous hook of the runtime.</summary>
    private ErrorOr<Success> StopNow(string turnId)
    {
        return _provider.GetRequiredService<IAgentConversationTurns>()
            .CancelAsync(new AgentConversationTurnKey(ORG_ID, USER_ID, PURPOSE, turnId), TestContext.Current.CancellationToken)
            .GetAwaiter().GetResult();
    }

    private static Task WithinAsync(Task task)
    {
        return task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    private async Task<decimal> BilledAsync()
    {
        using IServiceScope scope = _provider.CreateScope();
        List<TokenUsage> billed = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().TokenUsages
            .Include(static row => row.Components)
            .ToListAsync(TestContext.Current.CancellationToken);
        return billed.SelectMany(static row => row.Components).Sum(static component => component.Cost);
    }

    private void RuntimeSucceedsEveryRun()
    {
        byte[] trace = Encoding.UTF8.GetBytes("""{"type":"stage","stage":"started","ts":"2026-10-06T10:00:00Z"}""" + "\n");
        byte[] notes = Encoding.UTF8.GetBytes("notes the agent kept");

        _client.OnStartRun = request => Running(request.ExecutionId);
        _client.OnGetRun = id => new AgentRunMonitor
        {
            ExecutionId = id,
            Status = AgentRunStatus.Succeeded,
            EstimatedCostUsd = COST_PER_RUN,
            Result = new AgentRunResult($"answer of {id}", "session"),
        };
        _client.OnCompleteRun = id => new AgentRunMonitor { ExecutionId = id, Status = AgentRunStatus.Succeeded };
        _client.OnListRunFiles = _ => ErrorOrFactory.From<IReadOnlyList<AgentRunFileEntry>>(
        [
            Entry(TRACE_PATH, trace, AgentRunFileKind.Trace),
            Entry(OUT_PATH, notes, AgentRunFileKind.Artifact),
        ]);
        _client.OnGetRunFile = (_, path) => path == TRACE_PATH ? trace : notes;
        _client.OnGetRunCheckpoint = id =>
        {
            byte[] bundle = AgentRunSessionBundleContentTests.Bundle(
                AgentRunSessionBundleContentTests.ManifestJson(STAMP.Replace("\"x\"", $"\"{id}\"", StringComparison.Ordinal)));
            _bundles[id] = bundle;
            return new AgentRunCheckpoint(bundle, Convert.ToHexStringLower(SHA256.HashData(bundle)));
        };
    }

    private void RuntimeReportsCancelledRuns()
    {
        _client.OnCancelRun = id => new AgentRunMonitor
        {
            ExecutionId = id,
            Status = AgentRunStatus.Cancelled,
            EstimatedCostUsd = TEARDOWN_COST,
        };
        _client.OnGetRun = id => new AgentRunMonitor
        {
            ExecutionId = id,
            Status = AgentRunStatus.Cancelled,
            EstimatedCostUsd = TEARDOWN_COST,
        };
    }

    private static AgentRunMonitor Running(string id)
    {
        return new AgentRunMonitor
        {
            ExecutionId = id,
            Status = AgentRunStatus.Running,
            PollInterval = TimeSpan.FromMilliseconds(5),
        };
    }

    private static AgentRunFileEntry Entry(string path, byte[] content, AgentRunFileKind kind)
    {
        return new AgentRunFileEntry
        {
            Path = path,
            SizeBytes = content.LongLength,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(content)),
            Kind = kind,
        };
    }

    private static async Task<TokenUsage> SpendRecordAsync(UserDataDbContext context)
    {
        return await context.TokenUsages
            .Include(static row => row.Components)
            .SingleAsync(
                row => row.Components.Any(c => c.ComponentType == PricingComponentType.AgentRunSpend),
                TestContext.Current.CancellationToken);
    }

    private async Task<AgentConversation> SeedConversationAsync(string model)
    {
        var conversation = new AgentConversation
        {
            OrganizationId = ORG_ID,
            UserId = USER_ID,
            Purpose = PURPOSE,
            SubjectId = "WorkflowType",
            ModelId = model,
            Effort = "medium",
        };

        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = context.AgentConversations.Add(conversation);
        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return conversation;
    }

    private async Task<AgentConversationTurn> AddTurnAsync(
        AgentConversation conversation,
        int number,
        string model,
        string userId = USER_ID)
    {
        var turn = new AgentConversationTurn
        {
            ConversationId = conversation.Id,
            UserId = userId,
            Number = number,
            UserMessage = number == 1 ? "message one" : "message two",
            ModelId = model,
        };

        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = context.AgentConversationTurns.Add(turn);
        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return turn;
    }

    private async Task DispatchAsync(string turnId, string host, string? runId, DateTime dispatchedAt)
    {
        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        AgentConversationTurn row = await context.AgentConversationTurns.SingleAsync(t => t.Id == turnId, TestContext.Current.CancellationToken);
        row.Status = runId is null ? AgentConversationTurnStatus.Queued : AgentConversationTurnStatus.Running;
        row.HostInstanceId = host;
        row.JobId = "job-of-a-stopped-process";
        row.DispatchedAt = dispatchedAt;
        row.RunExecutionId = runId;
        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Moves the conversation's last activity past the retention window; returns its bundle's key, if any.</summary>
    private async Task<string> AgeAsync(string conversationId)
    {
        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        AgentConversation row = await context.AgentConversations.SingleAsync(c => c.Id == conversationId, TestContext.Current.CancellationToken);
        row.LastActivityAt = DateTime.UtcNow.AddDays(-8);
        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        AgentRunSessionBundle? bundle = await context.AgentRunSessionBundles
            .SingleOrDefaultAsync(b => b.ConversationId == conversationId, TestContext.Current.CancellationToken);

        return bundle?.StorageKey ?? string.Empty;
    }

    private async Task<AgentConversationTurn> ReadTurnAsync(string turnId)
    {
        using IServiceScope scope = _provider.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

        return await context.AgentConversationTurns.AsNoTracking().SingleAsync(row => row.Id == turnId, TestContext.Current.CancellationToken);
    }

    private async Task<AgentConversationTurnOutcome> RunAsync(AgentConversationTurn turn, bool resume = true)
    {
        return await _provider.GetRequiredService<IAgentConversationRunner>()
            .RunTurnAsync(Request(turn) with { ResumeSession = resume }, TestContext.Current.CancellationToken);
    }

    private async Task<AgentConversationTurnOutcome> RunAsync(
        AgentConversationTurn turn,
        bool resume,
        Func<AgentConversationRound, CancellationToken, Task<AgentConversationRoundReview>> review)
    {
        return await _provider.GetRequiredService<IAgentConversationRunner>().RunTurnAsync(
            Request(turn) with { ResumeSession = resume, ReviewRound = review, MaxRounds = 3 },
            TestContext.Current.CancellationToken);
    }

    private static AgentConversationTurnRequest Request(AgentConversationTurn turn)
    {
        return new AgentConversationTurnRequest(turn.Id, turn.UserMessage);
    }

    private static AgentConversationBilling Billing()
    {
        return new AgentConversationBilling(
            UsageType.LlmEditorAgentChat,
            TokenExecutionContext.WorkflowEditorAgent,
            "Workflow editor agent message");
    }

    /// <summary>
    /// A consumer of the shared layer for the test's purpose: a 15-minute turn, a week's retention.
    /// </summary>
    private sealed class ConversationTestConsumer(ConcurrentQueue<string> unfinished, ConcurrentQueue<string> dropped) : IAgentConversationConsumer
    {
        public const string LEFTOVERS = "leftovers";

        public Task ConversationDeletingAsync(AgentConversation conversation, CancellationToken cancellationToken)
        {
            dropped.Enqueue(conversation.Id);
            throw new InvalidOperationException("The files are away.");
        }

        public Task SweepLeftoversAsync(CancellationToken cancellationToken)
        {
            dropped.Enqueue(LEFTOVERS);
            throw new InvalidOperationException("The files are away.");
        }

        public Task TurnUnfinishedAsync(string turnId, CancellationToken cancellationToken)
        {
            unfinished.Enqueue(turnId);
            return Task.CompletedTask;
        }

        public string Purpose => PURPOSE;

        public AgentConversationPolicy Policy => new(7, 2, TimeSpan.FromMinutes(15));

        public AgentConversationBilling Billing(AgentConversation conversation)
        {
            return AgentConversationRunnerTests.Billing();
        }

        public Task<AgentConversationTurnRequest> StageTurnAsync(
            AgentConversationTurn turn,
            AgentConversation conversation,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(Request(turn));
        }
    }

    /// <summary>
    /// The in-memory storage with a switch that makes deletes fail, the way an unreachable bucket does.
    /// </summary>
    private sealed class DeleteRefusingFileStorage : TestFileStorageService, IFileStorageService
    {
        public bool RefuseDeletes { get; set; }

        public new Task DeleteAsync(string organizationId, string category, string key)
        {
            return RefuseDeletes
                ? throw new IOException("storage is unreachable")
                : base.DeleteAsync(organizationId, category, key);
        }
    }

    /// <summary>Runs an action once, just before a stop is written to the turn's row.</summary>
    private sealed class BeforeStopIsWritten : DbCommandInterceptor
    {
        public Action? Act { get; set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Act is Action act && command.CommandText.Contains("SET \"StopRequestedAt\"", StringComparison.Ordinal))
            {
                Act = null;
                act();
            }

            return ValueTask.FromResult(result);
        }
    }
}
