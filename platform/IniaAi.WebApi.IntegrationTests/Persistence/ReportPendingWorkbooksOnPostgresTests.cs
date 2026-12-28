using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Common.Enums;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Persistence.UserData.Repositories;
using IniaAi.Infrastructure.Persistence.UserData;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Persistence.UserData.Repositories;
using IniaAi.Infrastructure.Persistence.UserData.UnitOfWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.WebApi.IntegrationTests.Persistence;

/// <summary>
/// Inia's pending workbooks on a real PostgreSQL database, where the marker in a document's sources
/// is read as an array: the permanent delete removes a pending file's rows unless a run reads it,
/// and an upload of the same name and size never reuses one. Skips without a reachable PostgreSQL.
/// </summary>
public class ReportPendingWorkbooksOnPostgresTests : IClassFixture<PostgresUserDataDatabaseFixture>
{
    private const long SIZE = 4321;

    private readonly PostgresUserDataDatabaseFixture _fixture;

    public ReportPendingWorkbooksOnPostgresTests(PostgresUserDataDatabaseFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task APendingFile_IsDeletedPermanently_UnlessARunReadsIt_AndNoUploadReusesIt()
    {
        if (!_fixture.DatabaseAvailable)
        {
            Assert.Skip(CleanupServiceTestHarness.SKIP_REASON);
        }

        CancellationToken ct = TestContext.Current.CancellationToken;
        string organizationId = $"org-{Guid.NewGuid():N}"[..20];
        Document unread = Pending(organizationId, "Unread spread.xlsm");
        Document read = Pending(organizationId, "Read spread.xlsm");
        await using (UserDataDbContext setup = _fixture.CreateContext())
        {
            _ = setup.Organizations.Add(new Organization(organizationId, organizationId));
            _ = setup.FileMetadata.Add(unread.FileMetadata!);
            _ = setup.Documents.Add(unread);
            _ = setup.FileMetadata.Add(read.FileMetadata!);
            _ = setup.Documents.Add(read);
            _ = setup.DocumentInfos.Add(new DocumentInfo(read.Id) { JobId = Guid.NewGuid().ToString("N"), DocumentClass = "spread" });
            _ = await setup.SaveChangesAsync(ct);
        }

        await using (UserDataDbContext context = _fixture.CreateContext())
        {
            await using ServiceProvider services = Services(context);
            var userData = new UserDataUnitOfWork(context, services);
            Assert.Null(await userData.Documents.FindExistingDocumentAsync("Unread spread.xlsm", SIZE, organizationId));

            await new ReportPendingWorkbooks(userData, services.GetRequiredService<IFileStorageManager>(), NullLogger<ReportPendingWorkbooks>.Instance)
                .DeleteAsync(organizationId, [unread.Id, read.Id]);
        }

        await using UserDataDbContext check = _fixture.CreateContext();
        Assert.False(await check.Documents.IgnoreQueryFilters().AnyAsync(row => row.Id == unread.Id, ct));
        Assert.False(await check.FileMetadata.IgnoreQueryFilters().AnyAsync(row => row.Id == unread.FileMetadataId, ct));
        Assert.True(await check.Documents.AnyAsync(row => row.Id == read.Id, ct));
    }

    [Fact]
    public async Task ASweep_DeletesAnOldPendingFileThatNoSetNames_AndKeepsANamedOne()
    {
        if (!_fixture.DatabaseAvailable)
        {
            Assert.Skip(CleanupServiceTestHarness.SKIP_REASON);
        }

        CancellationToken ct = TestContext.Current.CancellationToken;
        string organizationId = $"org-{Guid.NewGuid():N}"[..20];
        Document orphan = Pending(organizationId, "Orphan spread.xlsm");
        Document named = Pending(organizationId, "Named spread.xlsm");
        orphan.CreatedAt = named.CreatedAt = DateTime.UtcNow.AddDays(-2);
        await using (UserDataDbContext setup = _fixture.CreateContext())
        {
            _ = setup.Organizations.Add(new Organization(organizationId, organizationId));
            _ = setup.FileMetadata.Add(orphan.FileMetadata!);
            _ = setup.Documents.Add(orphan);
            _ = setup.FileMetadata.Add(named.FileMetadata!);
            _ = setup.Documents.Add(named);
            var conversation = new AgentConversation { OrganizationId = organizationId, UserId = "analyst", Purpose = "report-agent", SubjectId = "run", ModelId = "model" };
            var turn = new AgentConversationTurn { ConversationId = conversation.Id, UserId = "analyst", Number = 1, UserMessage = "Raise it.", ModelId = "model" };
            var set = new ReportProposalSet { OrganizationId = organizationId, WorkflowExecutionId = "run", ConversationId = conversation.Id, TurnId = turn.Id };
            set.Items.Add(new ReportProposalItem
            {
                SetId = set.Id,
                Kind = ReportProposalItemKind.Workbook,
                TargetId = "workbook",
                BaseSha256 = new string('0', 64),
                NewContent = $"{{\"check\":{{\"file\":{{\"documentId\":\"{named.Id}\"}}}}}}",
                ArgumentsSha256 = new string('0', 64),
            });
            _ = setup.AgentConversations.Add(conversation);
            _ = setup.AgentConversationTurns.Add(turn);
            _ = setup.ReportProposalSets.Add(set);
            _ = await setup.SaveChangesAsync(ct);
        }

        await using (UserDataDbContext context = _fixture.CreateContext())
        {
            await using ServiceProvider services = Services(context);
            await new ReportPendingWorkbooks(new UserDataUnitOfWork(context, services), services.GetRequiredService<IFileStorageManager>(), NullLogger<ReportPendingWorkbooks>.Instance)
                .DeleteOrphansAsync(ct);
        }

        await using UserDataDbContext check = _fixture.CreateContext();
        Assert.False(await check.Documents.IgnoreQueryFilters().AnyAsync(row => row.Id == orphan.Id, ct));
        Assert.True(await check.Documents.AnyAsync(row => row.Id == named.Id, ct));
    }

    private static Document Pending(string organizationId, string name)
    {
        var file = new FileMetadata(organizationId, name, SIZE, StorageProvider.Database, Guid.NewGuid().ToString());
        return new Document(file, MediaType.ApplicationVndMsExcelSheetMacroEnabled12)
        {
            OrganizationId = organizationId,
            Name = Path.GetFileNameWithoutExtension(name),
            MadeFromDocumentId = Guid.NewGuid().ToString(),
            Sources = [Document.PENDING_WORKBOOK_SOURCE],
        };
    }

    private static ServiceProvider Services(UserDataDbContext context)
    {
        IServiceCollection services = new ServiceCollection()
            .AddSingleton(context)
            .AddScoped(typeof(IUserDataRepository<>), typeof(UserDataRepositoryWrapper<>))
            .AddScoped<IDocumentRepository, DocumentRepository>()
            .AddScoped<IFileMetadataRepository, FileMetadataRepository>();
        return IniaAi.Testing.DependencyInjection.TestFileStorageServices.AddTestFileStorage(services).BuildServiceProvider();
    }
}
