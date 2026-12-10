using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Enums;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.Documents.Enums;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing.DependencyInjection.Mocks;
using IniaAi.WebApi.IntegrationTests.Builders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IniaAi.WebApi.IntegrationTests.Authorization;

/// <summary>
/// Inia's routes on the real API with Inia on and a scripted runtime that holds each run: a
/// message on a completed report is accepted with 202, a second one is refused while the first
/// runs, a running report and another run's document are refused, and another organization's
/// report answers 404.
/// </summary>
public sealed class ReportAgentRoutesTests : IAsyncLifetime
{
    private const string MODEL = "us.anthropic.claude-sonnet-5-5";
    private const string MESSAGES = "api/v1/workflow-reports/{0}/conversation/messages";
    private const string CONVERSATION = "api/v1/workflow-reports/{0}/conversation";

    private readonly StubAgentRuntimeClient _runtime = new();
    private readonly List<string> _executionIds = [];
    private ClientBuilder _api = default!;
    private TestAccount _account = default!;
    private string _accessToken = string.Empty;

    public async ValueTask InitializeAsync()
    {
        _runtime.OnStartRun = static request => new AgentRunMonitor { ExecutionId = request.ExecutionId, Status = AgentRunStatus.Running, PollInterval = TimeSpan.FromMilliseconds(50) };
        _runtime.OnGetRun = static id => new AgentRunMonitor { ExecutionId = id, Status = AgentRunStatus.Running, PollInterval = TimeSpan.FromMilliseconds(50) };
        _runtime.OnCancelRun = static id => new AgentRunMonitor { ExecutionId = id, Status = AgentRunStatus.Cancelled };
        _api = ClientBuilder.WithSettings(
            new Dictionary<string, string>
            {
                ["PlatformSettings:ReportAgent:Enabled"] = "true",
                ["PlatformSettings:ReportAgent:Model"] = MODEL,
                ["PlatformSettings:AgentRuntime:Enabled"] = "true",
                ["PlatformSettings:AgentRuntime:AuthToken"] = "test-runtime-token",
                ["PlatformSettings:AgentRuntime:AllowedModels:0"] = MODEL,
            },
            services =>
            {
                _ = services.RemoveAll<IAgentRuntimeClient>();
                _ = services.AddSingleton<IAgentRuntimeClient>(_runtime);
            });
        _account = await TestAccount.CreateAsync(_api, ("other", true, false));
        (_accessToken, _) = await _account.SignInAsync();
    }

    public async ValueTask DisposeAsync()
    {
        using (IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope())
        {
            UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            _ = await db.AgentConversations.Where(row => row.SubjectId != null && _executionIds.Contains(row.SubjectId)).ExecuteDeleteAsync();
            List<string> jobIds = await db.WorkflowExecutions.IgnoreQueryFilters().Where(row => _executionIds.Contains(row.Id)).Select(static row => row.JobId!).ToListAsync();
            List<string> documentIds = await db.DocumentInfos.Where(row => jobIds.Contains(row.JobId!)).Select(static row => row.DocumentId).ToListAsync();
            _ = await db.Pages.Where(row => documentIds.Contains(row.DocumentId)).ExecuteDeleteAsync();
            _ = await db.DocumentInfos.Where(row => documentIds.Contains(row.DocumentId)).ExecuteDeleteAsync();
            List<string> fileIds = await db.Documents.IgnoreQueryFilters().Where(row => documentIds.Contains(row.Id)).Select(static row => row.FileMetadataId).ToListAsync();
            _ = await db.Documents.IgnoreQueryFilters().Where(row => documentIds.Contains(row.Id)).ExecuteDeleteAsync();
            _ = await db.FileMetadata.IgnoreQueryFilters().Where(row => fileIds.Contains(row.Id)).ExecuteDeleteAsync();
            _ = await db.ReportParagraphs.Where(row => _executionIds.Contains(row.Section.WorkflowReport.WorkflowExecutionId!)).ExecuteDeleteAsync();
            _ = await db.ReportSections.Where(row => _executionIds.Contains(row.WorkflowReport.WorkflowExecutionId!)).ExecuteDeleteAsync();
            _ = await db.WorkflowReports.IgnoreQueryFilters().Where(row => _executionIds.Contains(row.WorkflowExecutionId!)).ExecuteDeleteAsync();
            _ = await db.WorkflowExecutions.IgnoreQueryFilters().Where(row => _executionIds.Contains(row.Id)).ExecuteDeleteAsync();
        }

        await _account.DisposeAsync();
    }

    [Fact]
    public async Task AMessageOnACompletedReport_IsAccepted_AndASecondIsRefusedWhileItRuns()
    {
        Seeded run = await SeedAsync(_account.OrganizationId, WorkflowState.Draft);

        using HttpResponseMessage first = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, run.ExecutionId), new { message = "Where is net capital?" });
        using HttpResponseMessage second = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, run.ExecutionId), new { message = "And the ratio?" });
        using HttpResponseMessage conversation = await SendAsync(HttpMethod.Get, string.Format(CONVERSATION, run.ExecutionId));

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains(AgentConversationErrors.ALREADY_RUNNING_CODE, await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, conversation.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await conversation.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        JsonElement turn = Assert.Single(body.RootElement.GetProperty("turns").EnumerateArray());
        string turnId = turn.GetProperty("id").GetString()!;

        using HttpResponseMessage cancelled = await SendAsync(HttpMethod.Post, $"{string.Format(MESSAGES, run.ExecutionId)}/{turnId}/cancel");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
    }

    [Fact]
    public async Task AMessageOnARunningReport_IsRefused()
    {
        Seeded run = await SeedAsync(_account.OrganizationId, WorkflowState.Running);

        using HttpResponseMessage response = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, run.ExecutionId), new { message = "Where is net capital?" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(ReportAgentErrors.NOT_COMPLETED_CODE, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnotherOrganizationsReport_IsNotFound()
    {
        Seeded theirs = await SeedAsync(_account.OrganizationNamed("other"), WorkflowState.Draft);

        using HttpResponseMessage message = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, theirs.ExecutionId), new { message = "Where is net capital?" });
        using HttpResponseMessage conversation = await SendAsync(HttpMethod.Get, string.Format(CONVERSATION, theirs.ExecutionId));

        Assert.Equal(HttpStatusCode.NotFound, message.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, conversation.StatusCode);
    }

    [Fact]
    public async Task AMessageOfAnotherOrganizationsReport_CannotBeStopped()
    {
        Seeded theirs = await SeedAsync(_account.OrganizationNamed("other"), WorkflowState.Draft);
        string turnId;
        using (IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope())
        {
            UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            var conversation = new AgentConversation
            {
                OrganizationId = _account.OrganizationNamed("other"),
                UserId = _account.User.Id,
                Purpose = ReportAgentConversation.PURPOSE,
                SubjectId = theirs.ExecutionId,
                ModelId = MODEL,
            };
            var turn = new AgentConversationTurn
            {
                ConversationId = conversation.Id,
                UserId = _account.User.Id,
                Number = 1,
                UserMessage = "Where is net capital?",
                ModelId = MODEL,
                Status = AgentConversationTurnStatus.Completed,
            };
            db.AddRange(conversation, turn);
            _ = await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            turnId = turn.Id;
        }

        using HttpResponseMessage theirReport = await SendAsync(HttpMethod.Post, $"{string.Format(MESSAGES, theirs.ExecutionId)}/{turnId}/cancel");

        Assert.Equal(HttpStatusCode.NotFound, theirReport.StatusCode);
        Assert.Contains(AgentConversationErrors.NOT_FOUND_CODE, await theirReport.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APlaceOnAnotherRunsDocument_IsRefused()
    {
        Seeded run = await SeedAsync(_account.OrganizationId, WorkflowState.Draft);
        Seeded other = await SeedAsync(_account.OrganizationId, WorkflowState.Draft);

        using HttpResponseMessage response = await SendAsync(
            HttpMethod.Post,
            string.Format(MESSAGES, run.ExecutionId),
            new { message = "Is this right?", place = new { documentId = other.DocumentId, page = 1, quote = "412,618" } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(ReportAgentErrors.DOCUMENT_NOT_FOUND_CODE, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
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

        return await _api.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private async Task<Seeded> SeedAsync(string organizationId, WorkflowState state)
    {
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        string jobId = Guid.NewGuid().ToString("N");
        var execution = new WorkflowExecution { OrganizationId = organizationId, UserId = _account.User.Id, Title = "Inia route test", WorkflowState = state, JobId = jobId };
        var report = new WorkflowReport { OrganizationId = organizationId, UserId = _account.User.Id, WorkflowExecution = execution, Title = "Inia route test" };
        var section = new ReportSection { WorkflowReport = report, Title = "Capital" };
        var paragraph = new ReportParagraph { Section = section, Title = "Capital", Content = "Net capital was $421.6m." };
        var file = new FileMetadata(organizationId, "focus.pdf", 100, StorageProvider.Database);
        var document = new Document(file, MediaType.ApplicationPdf) { OrganizationId = organizationId, UserId = _account.User.Id, Name = "focus" };
        var page = new Page(document, 1, 1) { Text = "Net capital 412,618", Status = PageStatus.ProcessedSuccessfully };
        db.AddRange(execution, report, section, paragraph, file, document, page, new DocumentInfo(document.Id) { JobId = jobId, DocumentClass = "Focus" });
        _ = await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _executionIds.Add(execution.Id);
        return new Seeded(execution.Id, document.Id);
    }

    private sealed record Seeded(string ExecutionId, string DocumentId);
}
