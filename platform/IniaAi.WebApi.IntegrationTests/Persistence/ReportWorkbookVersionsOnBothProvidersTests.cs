using ErrorOr;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Enums;
using IniaAi.Common.Interfaces;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services.Reports;
using IniaAi.Configuration.Storage;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Persistence.UserData.Repositories;
using IniaAi.FileFormats;
using IniaAi.FileFormats.Word;
using IniaAi.Infrastructure.Persistence.UserData;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Persistence.UserData.UnitOfWork;
using TestFileStorageService = IniaAi.Testing.DependencyInjection.TestFileStorageService;
using TestFileStorageServices = IniaAi.Testing.DependencyInjection.TestFileStorageServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.WebApi.IntegrationTests.Persistence;

/// <summary>
/// Writes of one output workbook's next version sent at the same moment through two connections,
/// on a real server, each test on a database migrated from empty: two Accepts of sets that change
/// the same workbook, and an Accept and a restore. Exactly one makes the next version, the run
/// holds one current version, and no exception escapes. Skips a provider whose server is not set
/// or not reachable.
/// </summary>
public abstract class ReportWorkbookVersionsOnBothProvidersTests : IAsyncDisposable
{
    private const string TEST_DB_PREFIX = "iniaai_workbook_versions_";
    private const string GUARD_NAME = "the workbook versions guard";
    private const string ANALYST = "analyst";
    private const string OUTPUT_CLASS = "spread";
    private const MediaType WORKBOOK = MediaType.ApplicationVndOpenXmlFormatsOfficeDocumentSpreadsheetMlSheet;

    private readonly string _provider;
    private readonly ServiceProvider _shared;
    private DbContextOptions<UserDataDbContext>? _options;

    protected ReportWorkbookVersionsOnBothProvidersTests(string provider)
    {
        _provider = provider;
        IServiceCollection services = new ServiceCollection().AddLogging().AddOpenFileFormats().AddSingleton<IReportNotice, NoReportNotice>();
        _shared = TestFileStorageServices.AddTestFileStorage(services).BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        if (_options is not null)
        {
            await using UserDataDbContext cleanup = new(_options);
            _ = await cleanup.Database.EnsureDeletedAsync(CancellationToken.None);
        }

        await _shared.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task TwoAcceptsOfOneWorkbook_AtTheSameMoment_MakeOneNextVersion()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await MigratedDatabaseAsync(ct);
        Seeded seeded = await SeedAsync(ct);
        Proposed first = await ProposeAsync(seeded, ct);
        Proposed second = await ProposeAsync(seeded, ct);

        ErrorOr<Success>[] results = await Task.WhenAll(AcceptAsync(seeded, first, ct), AcceptAsync(seeded, second, ct));

        Assert.Single(results, static result => !result.IsError);
        Assert.Single(results, static result => result.IsError && result.FirstError.Code == ReportProposalErrors.SET_CHANGED_CODE);
        await using UserDataDbContext read = CreateContext();
        Assert.Equal(1, await read.ReportFileRevisions.CountAsync(row => row.WorkflowExecutionId == seeded.ExecutionId, ct));
        Assert.Single(await read.DocumentInfos.Where(row => row.JobId == seeded.JobId && row.ExcludedAt == null).ToListAsync(ct));
    }

    [Fact]
    public async Task AnAcceptAndARestoreOfOneWorkbook_AtTheSameMoment_OneWins()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await MigratedDatabaseAsync(ct);
        Seeded seeded = await SeedAsync(ct);
        Proposed accepted = await ProposeAsync(seeded, ct);
        Assert.False((await AcceptAsync(seeded, accepted, ct)).IsError);
        Proposed open = await ProposeAsync(seeded with { WorkbookId = accepted.PendingId }, ct);

        ErrorOr<Success>[] results = await Task.WhenAll(AcceptAsync(seeded, open, ct), RestoreAsync(seeded, accepted.PendingId, ct));

        Assert.Single(results, static result => !result.IsError);
        await using UserDataDbContext read = CreateContext();
        Assert.Equal([2, 3], await read.ReportFileRevisions.Where(row => row.WorkflowExecutionId == seeded.ExecutionId).OrderBy(static row => row.Version).Select(static row => row.Version).ToListAsync(ct));
        Assert.Single(await read.DocumentInfos.Where(row => row.JobId == seeded.JobId && row.ExcludedAt == null).ToListAsync(ct));
    }

    /// <summary>A new database for this test, migrated from empty, or a skip when the provider's server is not set or not reachable.</summary>
    private async Task MigratedDatabaseAsync(CancellationToken cancellationToken)
    {
        _options = await BothProvidersUserDataDatabase.OptionsOrSkipAsync(_provider, TEST_DB_PREFIX, GUARD_NAME, cancellationToken, retryOnFailure: true);
        await using UserDataDbContext setup = new(_options);
        await setup.Database.MigrateAsync(cancellationToken);
    }

    private UserDataDbContext CreateContext()
    {
        return new UserDataDbContext(_options!);
    }

    private async Task<ErrorOr<Success>> AcceptAsync(Seeded seeded, Proposed proposed, CancellationToken ct)
    {
        await using UserDataDbContext context = CreateContext();
        await using ServiceProvider repositories = Repositories(context);
        var userData = new UserDataUnitOfWork(context, repositories);
        var writer = new ReportParagraphWriter(userData, NullLogger<ReportParagraphWriter>.Instance, Versions(userData));
        return await writer.AcceptSetAsync(new SetAcceptance(new SetDecision(seeded.OrganizationId, seeded.ExecutionId, proposed.SetId, ANALYST), proposed.Version, Confirmed: false), ct);
    }

    private async Task<ErrorOr<Success>> RestoreAsync(Seeded seeded, string fileId, CancellationToken ct)
    {
        await using UserDataDbContext context = CreateContext();
        await using ServiceProvider repositories = Repositories(context);
        return await Versions(new UserDataUnitOfWork(context, repositories))
            .RestoreAsync(new WorkbookRestore(seeded.OrganizationId, seeded.ExecutionId, fileId, 1, SeenCurrent: 2, ANALYST), ct);
    }

    private ReportWorkbookVersions Versions(UserDataUnitOfWork userData)
    {
        return new ReportWorkbookVersions(
            userData,
            _shared.GetRequiredService<IFileStorageManager>(),
            _shared.GetRequiredService<IWorkbookToWordConverter>(),
            _shared.GetRequiredService<IReportNotice>(),
            _shared.GetRequiredService<IDocumentPageCounter>(),
            NullLogger<ReportWorkbookVersions>.Instance);
    }

    private static ServiceProvider Repositories(UserDataDbContext context)
    {
        return new ServiceCollection()
            .AddSingleton(context)
            .AddScoped(typeof(IUserDataRepository<>), typeof(UserDataRepositoryWrapper<>))
            .BuildServiceProvider();
    }

    /// <summary>A completed run whose output class holds one workbook, and the analyst's conversation on its report.</summary>
    private async Task<Seeded> SeedAsync(CancellationToken ct)
    {
        string organizationId = $"org-{Guid.NewGuid():N}"[..20];
        string jobId = Guid.NewGuid().ToString("N");
        var execution = new WorkflowExecution { OrganizationId = organizationId, Title = "Concurrent workbook versions", WorkflowState = WorkflowState.Confirmed, JobId = jobId };
        var workflow = new Workflow("Spread") { Id = execution.Id, OrganizationId = organizationId };
        _ = new DocumentClass(workflow, OUTPUT_CLASS) { DisplayName = "Spread", IsOutputDocument = true };
        Document workbook = Stored(organizationId, "Spread.xlsx");
        var conversation = new AgentConversation { OrganizationId = organizationId, UserId = ANALYST, Purpose = ReportAgentConversation.PURPOSE, SubjectId = execution.Id, ModelId = "model" };
        await using (UserDataDbContext setup = CreateContext())
        {
            setup.AddRange(new Organization(organizationId, organizationId), execution, workflow, workbook.FileMetadata!, workbook, new DocumentInfo(workbook.Id) { JobId = jobId, DocumentClass = OUTPUT_CLASS }, conversation);
            _ = await setup.SaveChangesAsync(ct);
        }

        return new Seeded(organizationId, execution.Id, jobId, conversation.Id, workbook.Id);
    }

    /// <summary>An open set of the analyst's that changes the workbook <see cref="Seeded.WorkbookId"/>, with its checked pending file.</summary>
    private async Task<Proposed> ProposeAsync(Seeded seeded, CancellationToken ct)
    {
        await using UserDataDbContext setup = CreateContext();
        int number = await setup.AgentConversationTurns.CountAsync(row => row.ConversationId == seeded.ConversationId, ct) + 1;
        var turn = new AgentConversationTurn { ConversationId = seeded.ConversationId, UserId = ANALYST, Number = number, UserMessage = "Raise revenue.", ModelId = "model", Status = AgentConversationTurnStatus.Completed };
        Document pending = Stored(seeded.OrganizationId, "spread-edit.xlsx");
        pending.MadeFromDocumentId = seeded.WorkbookId;
        pending.Sources = [Document.PENDING_WORKBOOK_SOURCE];
        var check = new ReportWorkbookCheck(1, Passed: true, [], Recalculated: false)
        {
            File = new ReportPendingWorkbook(pending.Id, new string('a', ReportProposalItem.SHA256_HEX_LENGTH), pending.FileMetadata!.SizeBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
        };
        var set = new ReportProposalSet { OrganizationId = seeded.OrganizationId, WorkflowExecutionId = seeded.ExecutionId, ConversationId = seeded.ConversationId, TurnId = turn.Id };
        set.Items.Add(new ReportProposalItem
        {
            SetId = set.Id,
            Kind = ReportProposalItemKind.Workbook,
            TargetId = seeded.WorkbookId,
            BaseSha256 = new string('b', ReportProposalItem.SHA256_HEX_LENGTH),
            NewContent = new ReportWorkbookProposal("Spread.xlsx", "spread.xlsx", ["Inputs!B2"], []) { Check = check }.ToJson(),
            Explanation = "The analyst asked for it.",
            ArgumentsSha256 = new string('0', ReportProposalItem.SHA256_HEX_LENGTH),
            TurnId = turn.Id,
        });
        setup.AddRange(turn, pending.FileMetadata!, pending, set);
        _ = await setup.SaveChangesAsync(ct);
        return new Proposed(set.Id, set.Version, pending.Id);
    }

    private Document Stored(string organizationId, string name)
    {
        byte[] bytes = [0x50, 0x4b, 0x05, 0x06];
        string key = Guid.NewGuid().ToString();
        _shared.GetRequiredService<TestFileStorageService>().AddTestFile(organizationId, StorageCategories.Documents, key, bytes);
        var file = new FileMetadata(organizationId, name, bytes.Length, StorageProvider.Database, key);
        return new Document(file, WORKBOOK) { OrganizationId = organizationId, Name = Path.GetFileNameWithoutExtension(name), Class = OUTPUT_CLASS };
    }

    private sealed record Seeded(string OrganizationId, string ExecutionId, string JobId, string ConversationId, string WorkbookId);

    private sealed record Proposed(string SetId, string Version, string PendingId);
}

public sealed class ReportWorkbookVersionsOnPostgresTests()
    : ReportWorkbookVersionsOnBothProvidersTests(BothProvidersUserDataDatabase.POSTGRESQL);

public sealed class ReportWorkbookVersionsOnSqlServerTests()
    : ReportWorkbookVersionsOnBothProvidersTests(BothProvidersUserDataDatabase.MSSQL);
