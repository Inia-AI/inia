using ErrorOr;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Persistence.UserData.Repositories;
using IniaAi.Infrastructure.Persistence.UserData;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Persistence.UserData.UnitOfWork;
using IniaAi.Infrastructure.Services;
using IniaAi.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.WebApi.IntegrationTests.Persistence;

/// <summary>
/// A late <c>propose_paragraph_edit</c> of Inia's against the end of its message and against Accept,
/// on a real server. The call is held at one statement while the other write runs, so each order is
/// certain: a message that settled or was stopped first refuses the call and keeps the checked text,
/// a settle that comes later waits for the call's commit, and an Accept waits for the call and writes
/// the text that was checked. Skips a provider whose server is not set or not reachable.
/// </summary>
public abstract class ReportProposalRacesOnBothProvidersTests
{
    private const string GUARD_NAME = "the proposal races guard";
    private const string ORIGINAL = "<p>Liquidity is adequate.</p>";
    private const string CHECKED = "<p>Liquidity is strong.</p>";
    private const string LATE = "<p>Liquidity is very strong.</p>";
    private const string ANALYST = "analyst";
    private const string ANSWER = "The final answer.";
    private const decimal COST_USD = 1.25m;

    // The call's last statement, after it wrote the draft, checks that the message may still propose.
    private const string UPDATE = "UPDATE";
    private const string TURNS = "AgentConversationTurns";

    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(20);

    private readonly MigratedUserDataDatabase _database;

    protected ReportProposalRacesOnBothProvidersTests(MigratedUserDataDatabase database)
    {
        _database = database;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALateProposal_IsRefused_WhenTheMessageSettledOrWasStoppedBeforeItsSave(bool stopped)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await _database.ReadyOrSkipAsync(GUARD_NAME, ct);
        Seeded seeded = await SeedAsync(ct);
        var beforeGuard = new HeldAtStatement(UPDATE, TURNS);
        Task<ErrorOr<ProposeParagraphEditResult>> late = ProposeAsync(seeded, beforeGuard, ct);
        await beforeGuard.Reached.WaitAsync(_limit, ct);

        await (stopped ? StopAsync(seeded, ct) : SettleAsync(seeded)).WaitAsync(_limit, ct);
        beforeGuard.Release();

        Assert.Equal(ReportProposalErrors.TurnClosed, (await late.WaitAsync(_limit, ct)).FirstError);
        ReportProposalSet set = await SetAsync(seeded, ct);
        Assert.Equal((seeded.Version, CHECKED), (set.Version, set.Items.Single().NewContent));
    }

    [Fact]
    public async Task ASettle_WaitsForAProposalBeingSaved_AndBothAreKept()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await _database.ReadyOrSkipAsync(GUARD_NAME, ct);
        Seeded seeded = await SeedAsync(ct);
        var beforeCommit = new HeldAtCommit();
        Task<ErrorOr<ProposeParagraphEditResult>> late = ProposeAsync(seeded, beforeCommit, ct);
        await beforeCommit.Reached.WaitAsync(_limit, ct);

        Task settle = SettleAsync(seeded);
        await Eventually.UntilAsync(() => _database.LockWaiters() > 0, "the settle to wait for the proposal", _limit, ct);
        Assert.False(settle.IsCompleted);
        beforeCommit.Release();

        Assert.False((await late.WaitAsync(_limit, ct)).IsError);
        await settle.WaitAsync(_limit, ct);
        Assert.Equal(LATE, (await SetAsync(seeded, ct)).Items.Single().NewContent);
        await using UserDataDbContext read = _database.CreateContext();
        AgentConversationTurn turn = await read.AgentConversationTurns.SingleAsync(row => row.Id == seeded.TurnId, ct);
        Assert.Equal((AgentConversationTurnStatus.Completed, COST_USD, ANSWER), (turn.Status, turn.CostUsd, turn.AnswerMarkdown));
    }

    [Fact]
    public async Task AnAccept_WaitsForALateProposal_AndWritesTheCheckedText()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await _database.ReadyOrSkipAsync(GUARD_NAME, ct);
        Seeded seeded = await SeedAsync(ct);
        var beforeGuard = new HeldAtStatement(UPDATE, TURNS);
        Task<ErrorOr<ProposeParagraphEditResult>> late = ProposeAsync(seeded, beforeGuard, ct);
        await beforeGuard.Reached.WaitAsync(_limit, ct);
        await SettleAsync(seeded).WaitAsync(_limit, ct);

        Task<ErrorOr<Success>> accept = AcceptAsync(seeded, ct);
        await Eventually.UntilAsync(() => _database.LockWaiters() > 0, "the Accept to wait for the proposal", _limit, ct);
        Assert.False(accept.IsCompleted);
        beforeGuard.Release();

        Assert.Equal(ReportProposalErrors.TurnClosed, (await late.WaitAsync(_limit, ct)).FirstError);
        Assert.False((await accept.WaitAsync(_limit, ct)).IsError);
        await using UserDataDbContext read = _database.CreateContext();
        Assert.Equal(CHECKED, (await read.ReportParagraphs.SingleAsync(row => row.Id == seeded.ParagraphId, ct)).Content);
    }

    /// <summary>A running message of the analyst's whose open draft changes one paragraph.</summary>
    private async Task<Seeded> SeedAsync(CancellationToken ct)
    {
        string organizationId = $"org-{Guid.NewGuid():N}"[..20];
        var execution = new WorkflowExecution { OrganizationId = organizationId, Title = "Late proposal" };
        var report = new WorkflowReport { OrganizationId = organizationId, WorkflowExecutionId = execution.Id, Title = "Report" };
        var section = new ReportSection { WorkflowReportId = report.Id, WorkflowReport = report, Title = "Liquidity" };
        var paragraph = new ReportParagraph { SectionId = section.Id, Section = section, Content = ORIGINAL };
        section.Paragraphs.Add(paragraph);
        report.Sections.Add(section);
        var conversation = new AgentConversation { OrganizationId = organizationId, UserId = ANALYST, Purpose = ReportAgentConversation.PURPOSE, SubjectId = execution.Id, ModelId = "model" };
        var turn = new AgentConversationTurn
        {
            ConversationId = conversation.Id,
            UserId = ANALYST,
            Number = 1,
            UserMessage = "Say it is strong.",
            ModelId = "model",
            Status = AgentConversationTurnStatus.Running,
            DispatchedAt = DateTime.UtcNow,
        };
        var set = new ReportProposalSet { OrganizationId = organizationId, WorkflowExecutionId = execution.Id, ConversationId = conversation.Id, TurnId = turn.Id };
        set.Items.Add(new ReportProposalItem
        {
            SetId = set.Id,
            TargetId = paragraph.Id,
            BaseSha256 = ReportParagraphWriter.BaseOf(ORIGINAL),
            OldContent = ORIGINAL,
            NewContent = CHECKED,
            Explanation = "The analyst asked for it.",
            ArgumentsSha256 = new string('0', ReportProposalItem.SHA256_HEX_LENGTH),
            TurnId = turn.Id,
        });
        await using UserDataDbContext setup = _database.CreateContext();
        setup.AddRange(execution, report, conversation, turn, set);
        _ = await setup.SaveChangesAsync(ct);
        return new Seeded(organizationId, execution.Id, paragraph.Id, turn.Id, set.Id, set.Version);
    }

    private async Task<ErrorOr<ProposeParagraphEditResult>> ProposeAsync(Seeded seeded, IInterceptor hold, CancellationToken ct)
    {
        await using UserDataDbContext context = _database.CreateContext(hold);
        await using ServiceProvider repositories = Repositories(context);

        // No figure names a document, so the handler never opens one.
        return await new ProposeParagraphEditCommandHandler(new UserDataUnitOfWork(context, repositories), documents: null!).Handle(
            new ProposeParagraphEditCommand(seeded.OrganizationId, seeded.ExecutionId, seeded.TurnId, seeded.ParagraphId, ReportParagraphWriter.BaseOf(ORIGINAL), LATE, "Stronger.", []), ct);
    }

    private async Task<ErrorOr<Success>> AcceptAsync(Seeded seeded, CancellationToken ct)
    {
        await using UserDataDbContext context = _database.CreateContext();
        await using ServiceProvider repositories = Repositories(context);
        return await new ReportParagraphWriter(new UserDataUnitOfWork(context, repositories), NullLogger<ReportParagraphWriter>.Instance)
            .AcceptSetAsync(new SetAcceptance(new SetDecision(seeded.OrganizationId, seeded.ExecutionId, seeded.SetId, ANALYST), seeded.Version, Confirmed: false), ct);
    }

    private async Task SettleAsync(Seeded seeded)
    {
        await using ServiceProvider services = new ServiceCollection().AddScoped(_ => _database.CreateContext()).BuildServiceProvider();
        var ledger = new AgentConversationLedger(
            services.GetRequiredService<IServiceScopeFactory>(),
            new AgentConversationEvents(NullLogger<AgentConversationEvents>.Instance),
            NullLogger<AgentConversationLedger>.Instance);
        _ = await ledger.SettleAsync(seeded.TurnId, new AgentConversationVerdict(AgentConversationTurnStatus.Completed, ANSWER, COST_USD, null) { RunCount = 1 });
    }

    private async Task StopAsync(Seeded seeded, CancellationToken ct)
    {
        await using UserDataDbContext context = _database.CreateContext();
        _ = await context.AgentConversationTurns
            .Where(row => row.Id == seeded.TurnId)
            .ExecuteUpdateAsync(static turn => turn.SetProperty(static row => row.StopRequestedAt, DateTime.UtcNow), ct);
    }

    private async Task<ReportProposalSet> SetAsync(Seeded seeded, CancellationToken ct)
    {
        await using UserDataDbContext read = _database.CreateContext();
        return await read.ReportProposalSets.Include(static row => row.Items).SingleAsync(row => row.Id == seeded.SetId, ct);
    }

    private static ServiceProvider Repositories(UserDataDbContext context)
    {
        return new ServiceCollection()
            .AddSingleton(context)
            .AddScoped(typeof(IUserDataRepository<>), typeof(UserDataRepositoryWrapper<>))
            .BuildServiceProvider();
    }

    private sealed record Seeded(string OrganizationId, string ExecutionId, string ParagraphId, string TurnId, string SetId, string Version);
}

[Collection(PostgresReportRaces.NAME)]
public sealed class ReportProposalRacesOnPostgresTests(PostgresMigratedUserDataDatabase database)
    : ReportProposalRacesOnBothProvidersTests(database);

[Collection(SqlServerReportRaces.NAME)]
public sealed class ReportProposalRacesOnSqlServerTests(SqlServerMigratedUserDataDatabase database)
    : ReportProposalRacesOnBothProvidersTests(database);
