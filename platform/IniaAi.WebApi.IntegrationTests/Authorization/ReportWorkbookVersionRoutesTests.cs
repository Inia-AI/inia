using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using IniaAi.Common.Enums;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Enums;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.WebApi.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApi.IntegrationTests.Authorization;

/// <summary>
/// The workbook versions routes on the real API: the organization's own report lists the
/// versions of its output workbook and restores one as the next version; another organization's
/// report answers 404 on these and on the preview, by any version's file, and nothing is written.
/// </summary>
public sealed class ReportWorkbookVersionRoutesTests : IClassFixture<ApiTestFixture>, IAsyncLifetime
{
    private const string VERSIONS = "api/v1/workflow-reports/{0}/workbooks/{1}/versions";
    private const string RESTORE = "api/v1/workflow-reports/{0}/workbooks/{1}/versions/{2}/restore";
    private const string PREVIEW = "api/v1/workflow-reports/{0}/workbooks/{1}/preview?changedFileId={2}";
    private const string OUTPUT_CLASS = "spread";

    private readonly ApiTestFixture _fixture;
    private readonly List<Seeded> _seeded = [];
    private TestAccount _account = default!;
    private string _accessToken = string.Empty;

    public ReportWorkbookVersionRoutesTests(ApiTestFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        _account = await TestAccount.CreateAsync(_fixture.ClientBuilder, ("other", true, false));
        (_accessToken, _) = await _account.SignInAsync();
    }

    public async ValueTask DisposeAsync()
    {
        using (IServiceScope scope = _fixture.ClientBuilder.CurrentScope.ServiceProvider.CreateScope())
        {
            UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            List<string> executionIds = [.. _seeded.Select(static seeded => seeded.ExecutionId)];
            List<string> documentIds = [.. _seeded.SelectMany(static seeded => new[] { seeded.FirstId, seeded.SecondId })];
            _ = await db.ReportFileRevisions.IgnoreQueryFilters().Where(row => executionIds.Contains(row.WorkflowExecutionId)).ExecuteDeleteAsync();
            _ = await db.DocumentInfos.Where(row => documentIds.Contains(row.DocumentId)).ExecuteDeleteAsync();
            List<string> fileIds = await db.Documents.IgnoreQueryFilters().Where(row => documentIds.Contains(row.Id)).Select(static row => row.FileMetadataId).ToListAsync();
            _ = await db.Documents.IgnoreQueryFilters().Where(row => documentIds.Contains(row.Id)).ExecuteDeleteAsync();
            _ = await db.FileMetadata.IgnoreQueryFilters().Where(row => fileIds.Contains(row.Id)).ExecuteDeleteAsync();
            _ = await db.Set<DocumentClass>().IgnoreQueryFilters().Where(row => executionIds.Contains(row.WorkflowId!)).ExecuteDeleteAsync();
            _ = await db.Workflows.IgnoreQueryFilters().Where(row => executionIds.Contains(row.Id)).ExecuteDeleteAsync();
            _ = await db.WorkflowExecutions.IgnoreQueryFilters().Where(row => executionIds.Contains(row.Id)).ExecuteDeleteAsync();
        }

        await _account.DisposeAsync();
    }

    [Fact]
    public async Task TheOrganizationsOwnReport_ListsItsWorkbooksVersions_AndRestoresOneAsTheNextVersion()
    {
        Seeded run = await SeedAsync(_account.OrganizationId);

        using HttpResponseMessage listed = await SendAsync(HttpMethod.Get, string.Format(VERSIONS, run.ExecutionId, run.FirstId));
        using HttpResponseMessage restored = await SendAsync(HttpMethod.Post, string.Format(RESTORE, run.ExecutionId, run.SecondId, 1), new { currentVersion = 2 });
        using HttpResponseMessage outdated = await SendAsync(HttpMethod.Post, string.Format(RESTORE, run.ExecutionId, run.SecondId, 2), new { currentVersion = 2 });

        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using JsonDocument versions = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal([2, 1], versions.RootElement.EnumerateArray().Select(static version => version.GetProperty("number").GetInt32()));
        Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, outdated.StatusCode);
        Assert.Equal([2, 3], await RevisionVersionsAsync(run.ExecutionId));
    }

    [Fact]
    public async Task AnotherOrganizationsReport_IsNotFound_ByAnyVersionsFile_AndNothingIsRestored()
    {
        Seeded theirs = await SeedAsync(_account.OrganizationNamed("other"));

        using HttpResponseMessage first = await SendAsync(HttpMethod.Get, string.Format(VERSIONS, theirs.ExecutionId, theirs.FirstId));
        using HttpResponseMessage second = await SendAsync(HttpMethod.Get, string.Format(VERSIONS, theirs.ExecutionId, theirs.SecondId));
        using HttpResponseMessage preview = await SendAsync(HttpMethod.Get, string.Format(PREVIEW, theirs.ExecutionId, theirs.FirstId, theirs.SecondId));
        using HttpResponseMessage restore = await SendAsync(HttpMethod.Post, string.Format(RESTORE, theirs.ExecutionId, theirs.SecondId, 1));

        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, preview.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, restore.StatusCode);
        Assert.Equal([2], await RevisionVersionsAsync(theirs.ExecutionId));
    }

    private async Task<List<int>> RevisionVersionsAsync(string executionId)
    {
        using IServiceScope scope = _fixture.ClientBuilder.CurrentScope.ServiceProvider.CreateScope();
        UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        return await db.ReportFileRevisions.IgnoreQueryFilters().Where(row => row.WorkflowExecutionId == executionId).OrderBy(static row => row.Version).Select(static row => row.Version).ToListAsync();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        request.Headers.Add("X-Tenant-Id", _account.OrganizationId);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await _fixture.ClientBuilder.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>A completed run of <paramref name="organizationId"/> whose output workbook has a second version from an accepted set.</summary>
    private async Task<Seeded> SeedAsync(string organizationId)
    {
        using IServiceScope scope = _fixture.ClientBuilder.CurrentScope.ServiceProvider.CreateScope();
        UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        string jobId = Guid.NewGuid().ToString("N");
        var execution = new WorkflowExecution { OrganizationId = organizationId, UserId = _account.User.Id, Title = "Workbook versions route test", WorkflowState = WorkflowState.Confirmed, JobId = jobId };
        var workflow = new Workflow("Spread") { Id = execution.Id, OrganizationId = organizationId };
        _ = new DocumentClass(workflow, OUTPUT_CLASS) { DisplayName = "Spread", IsOutputDocument = true };
        var firstFile = new FileMetadata(organizationId, "spread.xlsx", 100, StorageProvider.Database);
        var secondFile = new FileMetadata(organizationId, "spread.xlsx", 100, StorageProvider.Database);
        var first = new Document(firstFile, MediaType.ApplicationVndOpenXmlFormatsOfficeDocumentSpreadsheetMlSheet) { OrganizationId = organizationId, Name = "spread", Class = OUTPUT_CLASS };
        var second = new Document(secondFile, MediaType.ApplicationVndOpenXmlFormatsOfficeDocumentSpreadsheetMlSheet) { OrganizationId = organizationId, Name = "spread", Class = OUTPUT_CLASS };
        var replaced = new DocumentInfo(first.Id) { JobId = jobId, DocumentClass = OUTPUT_CLASS };
        replaced.ExcludeFromRun(DocumentInfo.REPLACED_BY_EDIT, DateTime.UtcNow);
        db.AddRange(
            execution,
            workflow,
            firstFile,
            secondFile,
            first,
            second,
            replaced,
            new DocumentInfo(second.Id) { JobId = jobId, DocumentClass = OUTPUT_CLASS },
            new ReportFileRevision
            {
                OrganizationId = organizationId,
                WorkflowExecutionId = execution.Id,
                DocumentClass = OUTPUT_CLASS,
                FirstDocumentId = first.Id,
                Version = 2,
                ReplacedDocumentId = first.Id,
                ReplacementDocumentId = second.Id,
                Origin = ReportFileRevisionOrigin.Accept,
                UserId = _account.User.Id,
            });
        _ = await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var seeded = new Seeded(execution.Id, first.Id, second.Id);
        _seeded.Add(seeded);
        return seeded;
    }

    private sealed record Seeded(string ExecutionId, string FirstId, string SecondId);
}
