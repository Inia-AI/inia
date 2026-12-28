using ErrorOr;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Persistence.UserData.Repositories;
using IniaAi.Infrastructure.Persistence.UserData;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Persistence.UserData.UnitOfWork;
using IniaAi.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.WebApi.IntegrationTests.Persistence;

/// <summary>
/// Writes of one paragraph sent at the same moment through two connections, on a real server: two
/// saves from the same base, an Accept of Inia's set and a hand edit, an Accept and a Discard of one
/// set, and an Accept while a delete of the paragraph's section is held. The row locks put one
/// before the other and no exception escapes. Skips a provider whose server is not set or not reachable.
/// </summary>
public abstract class ReportParagraphWritesOnBothProvidersTests
{
    private const string ORIGINAL = "<p>Liquidity is adequate.</p>";
    private const string PROPOSED = "<p>Liquidity is strong.</p>";
    private const string ANALYST = "analyst";
    private const string GUARD_NAME = "the paragraph writes guard";
    private const string PROPOSAL_SETS = "ReportProposalSets";

    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(20);

    private readonly MigratedUserDataDatabase _database;

    protected ReportParagraphWritesOnBothProvidersTests(MigratedUserDataDatabase database)
    {
        _database = database;
    }

    [Fact]
    public async Task TwoSavesFromTheSameBase_AtTheSameMoment_WriteOnceAndRecordOneRevision()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await _database.ReadyOrSkipAsync(GUARD_NAME, ct);
        string organizationId = $"org-{Guid.NewGuid():N}"[..20];
        var execution = new WorkflowExecution { OrganizationId = organizationId, Title = "Concurrent saves" };
        var report = new WorkflowReport { OrganizationId = organizationId, WorkflowExecutionId = execution.Id, Title = "Report" };
        var section = new ReportSection { WorkflowReportId = report.Id, WorkflowReport = report, Title = "Liquidity" };
        var paragraph = new ReportParagraph { SectionId = section.Id, Section = section, Content = ORIGINAL };
        section.Paragraphs.Add(paragraph);
        report.Sections.Add(section);
        await using (UserDataDbContext setup = _database.CreateContext())
        {
            _ = setup.WorkflowExecutions.Add(execution);
            _ = setup.WorkflowReports.Add(report);
            _ = await setup.SaveChangesAsync(ct);
        }

        string seenBase = ReportParagraphWriter.BaseOf(ORIGINAL);
        ErrorOr<Success>[] results = await Task.WhenAll(
            SaveAsync(organizationId, execution.Id, paragraph.Id, "<p>Liquidity is strong.</p>", seenBase, ct),
            SaveAsync(organizationId, execution.Id, paragraph.Id, "<p>Liquidity is weak.</p>", seenBase, ct));

        Assert.Single(results, result => !result.IsError);
        Assert.Single(results, result => result.IsError && result.FirstError.Code == ReportParagraphWriter.CHANGED_CODE);
        await using UserDataDbContext read = _database.CreateContext();
        Assert.Equal(1, await read.ReportParagraphRevisions.CountAsync(revision => revision.ReportParagraphId == paragraph.Id, ct));
        string stored = (await read.ReportParagraphs.SingleAsync(row => row.Id == paragraph.Id, ct)).Content!;
        Assert.Equal(
            (await read.ReportParagraphRevisions.SingleAsync(revision => revision.ReportParagraphId == paragraph.Id, ct)).NewContent,
            stored);
    }

    [Fact]
    public async Task AnAcceptAndAHandEditOfTheSameParagraph_AtTheSameMoment_WriteOnce_AndTheSetEndsAcceptedOrStale()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await _database.ReadyOrSkipAsync(GUARD_NAME, ct);
        Seeded seeded = await SeedSetAsync(ct);

        ErrorOr<Success>[] results = await Task.WhenAll(
            AcceptAsync(seeded, ct),
            SaveAsync(seeded.OrganizationId, seeded.ExecutionId, seeded.ParagraphId, "<p>Liquidity is weak.</p>", ReportParagraphWriter.BaseOf(ORIGINAL), ct));

        Assert.Single(results, result => !result.IsError);
        await using UserDataDbContext read = _database.CreateContext();
        ReportProposalSet set = await read.ReportProposalSets.SingleAsync(row => row.Id == seeded.SetId, ct);
        string stored = (await read.ReportParagraphs.SingleAsync(row => row.Id == seeded.ParagraphId, ct)).Content!;
        Assert.Equal(1, await read.ReportParagraphRevisions.CountAsync(revision => revision.ReportParagraphId == seeded.ParagraphId, ct));
        if (results[0].IsError)
        {
            Assert.Equal(ReportProposalSetState.Stale, set.State);
            Assert.Equal("<p>Liquidity is weak.</p>", stored);
        }
        else
        {
            Assert.Equal(ReportProposalSetState.Accepted, set.State);
            Assert.Equal(PROPOSED, stored);
        }
    }

    [Fact]
    public async Task AnAcceptAndADiscardOfOneSet_AtTheSameMoment_OneWins_AndTheReportMatchesIt()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await _database.ReadyOrSkipAsync(GUARD_NAME, ct);
        Seeded seeded = await SeedSetAsync(ct);

        ErrorOr<Success>[] results = await Task.WhenAll(AcceptAsync(seeded, ct), DiscardAsync(seeded, ct));

        Assert.Single(results, result => !result.IsError);
        await using UserDataDbContext read = _database.CreateContext();
        ReportProposalSet set = await read.ReportProposalSets.SingleAsync(row => row.Id == seeded.SetId, ct);
        string stored = (await read.ReportParagraphs.SingleAsync(row => row.Id == seeded.ParagraphId, ct)).Content!;
        if (results[0].IsError)
        {
            Assert.Equal(ReportProposalSetState.Discarded, set.State);
            Assert.Equal(ORIGINAL, stored);
        }
        else
        {
            Assert.Equal(ReportProposalSetState.Accepted, set.State);
            Assert.Equal(PROPOSED, stored);
        }
    }

    [Fact]
    public async Task AnAccept_WaitsForADeleteOfTheSection_AndThenWritesNothing()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await _database.ReadyOrSkipAsync(GUARD_NAME, ct);
        Seeded seeded = await SeedSetAsync(ct);

        // The delete has read the paragraphs and written nothing yet, so only its own row lock keeps an Accept out.
        var beforeItsWrites = new HeldAtStatement(PROPOSAL_SETS);
        Task<ErrorOr<Success>> delete = DeleteSectionAsync(seeded, beforeItsWrites, ct);
        await beforeItsWrites.Reached.WaitAsync(_limit, ct);

        Task<ErrorOr<Success>> accept = AcceptAsync(seeded, ct);
        await Eventually.UntilAsync(() => accept.IsCompleted || _database.LockWaiters() > 0, "the Accept to wait for the delete, or to end", _limit, ct);
        Assert.False(accept.IsCompleted, "The Accept ran while the delete held the section's paragraphs.");
        beforeItsWrites.Release();

        Assert.False((await delete.WaitAsync(_limit, ct)).IsError);
        Assert.True((await accept.WaitAsync(_limit, ct)).IsError);
        await using UserDataDbContext read = _database.CreateContext();
        ReportProposalSet set = await read.ReportProposalSets.SingleAsync(row => row.Id == seeded.SetId, ct);
        ReportParagraph paragraph = await read.ReportParagraphs.IgnoreQueryFilters().SingleAsync(row => row.Id == seeded.ParagraphId, ct);
        Assert.Equal((ReportProposalSetState.Stale, true, ORIGINAL), (set.State, paragraph.IsDeleted, paragraph.Content));
    }

    private async Task<Seeded> SeedSetAsync(CancellationToken ct)
    {
        string organizationId = $"org-{Guid.NewGuid():N}"[..20];
        var execution = new WorkflowExecution { OrganizationId = organizationId, Title = "Concurrent accept" };
        var report = new WorkflowReport { OrganizationId = organizationId, WorkflowExecutionId = execution.Id, Title = "Report" };
        var section = new ReportSection { WorkflowReportId = report.Id, WorkflowReport = report, Title = "Liquidity" };
        var paragraph = new ReportParagraph { SectionId = section.Id, Section = section, Content = ORIGINAL };
        section.Paragraphs.Add(paragraph);
        report.Sections.Add(section);
        var conversation = new AgentConversation
        {
            OrganizationId = organizationId,
            UserId = ANALYST,
            Purpose = ReportAgentConversation.PURPOSE,
            SubjectId = execution.Id,
            ModelId = "model",
        };
        var turn = new AgentConversationTurn
        {
            ConversationId = conversation.Id,
            UserId = ANALYST,
            Number = 1,
            UserMessage = "Say it is strong.",
            ModelId = "model",
            Status = AgentConversationTurnStatus.Completed,
        };
        var set = new ReportProposalSet { OrganizationId = organizationId, WorkflowExecutionId = execution.Id, ConversationId = conversation.Id, TurnId = turn.Id };
        set.Items.Add(new ReportProposalItem
        {
            SetId = set.Id,
            TargetId = paragraph.Id,
            BaseSha256 = ReportParagraphWriter.BaseOf(ORIGINAL),
            OldContent = ORIGINAL,
            NewContent = PROPOSED,
            Explanation = "The analyst asked for it.",
            ArgumentsSha256 = new string('0', ReportProposalItem.SHA256_HEX_LENGTH),
        });
        await using (UserDataDbContext setup = _database.CreateContext())
        {
            _ = setup.WorkflowExecutions.Add(execution);
            _ = setup.WorkflowReports.Add(report);
            _ = setup.AgentConversations.Add(conversation);
            _ = setup.AgentConversationTurns.Add(turn);
            _ = setup.ReportProposalSets.Add(set);
            _ = await setup.SaveChangesAsync(ct);
        }

        return new Seeded(organizationId, execution.Id, section.Id, paragraph.Id, set.Id, set.Version);
    }

    private async Task<ErrorOr<Success>> AcceptAsync(Seeded seeded, CancellationToken ct)
    {
        await using UserDataDbContext context = _database.CreateContext();
        await using ServiceProvider repositories = Repositories(context);
        var writer = new ReportParagraphWriter(new UserDataUnitOfWork(context, repositories), NullLogger<ReportParagraphWriter>.Instance);
        return await writer.AcceptSetAsync(new SetAcceptance(new SetDecision(seeded.OrganizationId, seeded.ExecutionId, seeded.SetId, ANALYST), seeded.Version, Confirmed: false), ct);
    }

    private async Task<ErrorOr<Success>> DiscardAsync(Seeded seeded, CancellationToken ct)
    {
        await using UserDataDbContext context = _database.CreateContext();
        await using ServiceProvider repositories = Repositories(context);
        await using ServiceProvider storage = IniaAi.Testing.DependencyInjection.TestFileStorageServices.AddTestFileStorage(new ServiceCollection()).BuildServiceProvider();
        var userData = new UserDataUnitOfWork(context, repositories);
        var pending = new ReportPendingWorkbooks(userData, storage.GetRequiredService<IFileStorageManager>(), NullLogger<ReportPendingWorkbooks>.Instance);
        return await new DiscardReportProposalSetCommandHandler(userData, pending)
            .Handle(new DiscardReportProposalSetCommand(seeded.OrganizationId, ANALYST, seeded.ExecutionId, seeded.SetId), ct);
    }

    private async Task<ErrorOr<Success>> DeleteSectionAsync(Seeded seeded, HeldAtStatement hold, CancellationToken ct)
    {
        await using UserDataDbContext context = _database.CreateContext(hold);
        await using ServiceProvider repositories = Repositories(context);
        return await new ReportParagraphWriter(new UserDataUnitOfWork(context, repositories), NullLogger<ReportParagraphWriter>.Instance)
            .DeleteSectionAsync(seeded.OrganizationId, seeded.ExecutionId, seeded.SectionId, ANALYST, ct);
    }

    private static ServiceProvider Repositories(UserDataDbContext context)
    {
        return new ServiceCollection()
            .AddSingleton(context)
            .AddScoped(typeof(IUserDataRepository<>), typeof(UserDataRepositoryWrapper<>))
            .BuildServiceProvider();
    }

    private sealed record Seeded(string OrganizationId, string ExecutionId, string SectionId, string ParagraphId, string SetId, string Version);

    private async Task<ErrorOr<Success>> SaveAsync(string organizationId, string executionId, string paragraphId, string content, string baseSha256, CancellationToken ct)
    {
        await using UserDataDbContext context = _database.CreateContext();
        await using ServiceProvider repositories = new ServiceCollection()
            .AddSingleton(context)
            .AddScoped(typeof(IUserDataRepository<>), typeof(UserDataRepositoryWrapper<>))
            .BuildServiceProvider();
        var writer = new ReportParagraphWriter(new UserDataUnitOfWork(context, repositories), NullLogger<ReportParagraphWriter>.Instance);

        return await writer.EditAsync(
            new ParagraphTarget(organizationId, executionId, paragraphId, "analyst"),
            new ParagraphEdit(null, null, null, content, baseSha256),
            ct);
    }
}

[Collection(PostgresReportRaces.NAME)]
public sealed class ReportParagraphWritesOnPostgresTests(PostgresMigratedUserDataDatabase database)
    : ReportParagraphWritesOnBothProvidersTests(database);

[Collection(SqlServerReportRaces.NAME)]
public sealed class ReportParagraphWritesOnSqlServerTests(SqlServerMigratedUserDataDatabase database)
    : ReportParagraphWritesOnBothProvidersTests(database);
