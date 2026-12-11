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
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing;
using IniaAi.Testing.DependencyInjection.Mocks;
using IniaAi.WebApi.IntegrationTests.Builders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IniaAi.WebApi.IntegrationTests.Authorization;

/// <summary>
/// Inia's routes on the real API with Inia on and a scripted runtime that holds each run: a
/// message on a completed report is accepted with 202; a second one, in that conversation or
/// another of the analyst's, and New conversation are refused while it runs; an older
/// conversation continues; a colleague of the same organization reaches none of the analyst's
/// conversations; a running report and another run's document are refused, and another
/// organization's report answers 404.
/// </summary>
public sealed class ReportAgentRoutesTests : IAsyncLifetime
{
    private const string MODEL = "us.anthropic.claude-sonnet-5-5";
    private const string CONVERSATIONS = "api/v1/workflow-reports/{0}/conversations";
    private const string CONVERSATION = "api/v1/workflow-reports/{0}/conversations/{1}";
    private const string MESSAGES = "api/v1/workflow-reports/{0}/conversations/{1}/messages";
    private const string CANCEL = "api/v1/workflow-reports/{0}/conversations/{1}/messages/{2}/cancel";
    private const string MISSING = "missing";

    private readonly StubAgentRuntimeClient _runtime = new();
    private readonly List<string> _executionIds = [];
    private ClientBuilder _api = default!;
    private TestAccount _account = default!;
    private TestAccount _colleague = default!;
    private string _accessToken = string.Empty;
    private string _colleagueToken = string.Empty;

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
        _colleague = await TestAccount.CreateAsync(_api);
        using (IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope())
        {
            UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            _ = db.UserOrganizations.Add(new UserOrganization { UserId = _colleague.User.Id, OrganizationId = _account.OrganizationId });
            _ = await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        (_colleagueToken, _) = await _colleague.SignInAsync();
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

        await _colleague.DisposeAsync();
        await _account.DisposeAsync();
    }

    [Fact]
    public async Task AMessage_IsAccepted_ASecondIsRefusedWhileItRuns_InAnyOfTheAnalystsConversations_AndAnOlderOneContinues()
    {
        Seeded run = await SeedAsync(_account.OrganizationId, WorkflowState.Draft);
        string older = await StartAsync(run.ExecutionId);

        using HttpResponseMessage first = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, run.ExecutionId, older), new { message = "Where is net capital?" });
        using HttpResponseMessage second = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, run.ExecutionId, older), new { message = "And the ratio?" });
        using HttpResponseMessage newWhileRunning = await SendAsync(HttpMethod.Post, string.Format(CONVERSATIONS, run.ExecutionId));
        string turnId = await IdOfAsync(first);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains(AgentConversationErrors.ALREADY_RUNNING_CODE, await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, newWhileRunning.StatusCode);
        Assert.Contains(AgentConversationErrors.STILL_ANSWERING_CODE, await newWhileRunning.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

        using HttpResponseMessage cancelled = await SendAsync(HttpMethod.Post, string.Format(CANCEL, run.ExecutionId, older, turnId));
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        await SettledAsync(turnId);
        string newer = await StartAsync(run.ExecutionId);
        using HttpResponseMessage inNewer = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, run.ExecutionId, newer), new { message = "What changed?" });
        using HttpResponseMessage intoOlder = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, run.ExecutionId, older), new { message = "Back to capital" });
        Assert.Equal(HttpStatusCode.Accepted, inNewer.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, intoOlder.StatusCode);

        string newerTurn = await IdOfAsync(inNewer);
        using HttpResponseMessage stopNewer = await SendAsync(HttpMethod.Post, string.Format(CANCEL, run.ExecutionId, newer, newerTurn));
        await SettledAsync(newerTurn);
        using HttpResponseMessage continued = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, run.ExecutionId, older), new { message = "Back to capital" });
        Assert.Equal(HttpStatusCode.Accepted, continued.StatusCode);

        using HttpResponseMessage listed = await SendAsync(HttpMethod.Get, string.Format(CONVERSATIONS, run.ExecutionId));
        using JsonDocument list = JsonDocument.Parse(await listed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal([newer, older], list.RootElement.EnumerateArray().Select(static row => row.GetProperty("id").GetString()));
        using HttpResponseMessage read = await SendAsync(HttpMethod.Get, string.Format(CONVERSATION, run.ExecutionId, older));
        using JsonDocument thread = JsonDocument.Parse(await read.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, thread.RootElement.GetProperty("turns").GetArrayLength());
    }

    [Fact]
    public async Task AColleagueInTheSameOrganization_ReachesNoneOfTheAnalystsConversations()
    {
        Seeded run = await SeedAsync(_account.OrganizationId, WorkflowState.Draft);
        string mine = await StartAsync(run.ExecutionId);
        using HttpResponseMessage sent = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, run.ExecutionId, mine), new { message = "Where is net capital?" });
        string turnId = await IdOfAsync(sent);

        using HttpResponseMessage read = await SendAsync(HttpMethod.Get, string.Format(CONVERSATION, run.ExecutionId, mine), asColleague: true);
        using HttpResponseMessage send = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, run.ExecutionId, mine), new { message = "Mine now" }, asColleague: true);
        using HttpResponseMessage stop = await SendAsync(HttpMethod.Post, string.Format(CANCEL, run.ExecutionId, mine, turnId), asColleague: true);
        using HttpResponseMessage theirList = await SendAsync(HttpMethod.Get, string.Format(CONVERSATIONS, run.ExecutionId), asColleague: true);
        using HttpResponseMessage theirNew = await SendAsync(HttpMethod.Post, string.Format(CONVERSATIONS, run.ExecutionId), asColleague: true);

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, stop.StatusCode);
        Assert.Equal("[]", await theirList.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Created, theirNew.StatusCode);
        Assert.True(TurnInFlight(turnId));
    }

    [Fact]
    public async Task AMessageOnARunningReport_IsRefused()
    {
        Seeded run = await SeedAsync(_account.OrganizationId, WorkflowState.Running);

        using HttpResponseMessage response = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, run.ExecutionId, await StartAsync(run.ExecutionId)), new { message = "Where is net capital?" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(ReportAgentErrors.NOT_COMPLETED_CODE, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnotherOrganizationsReport_IsNotFound()
    {
        Seeded theirs = await SeedAsync(_account.OrganizationNamed("other"), WorkflowState.Draft);

        using HttpResponseMessage message = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, theirs.ExecutionId, MISSING), new { message = "Where is net capital?" });
        using HttpResponseMessage conversation = await SendAsync(HttpMethod.Get, string.Format(CONVERSATION, theirs.ExecutionId, MISSING));
        using HttpResponseMessage started = await SendAsync(HttpMethod.Post, string.Format(CONVERSATIONS, theirs.ExecutionId));
        using HttpResponseMessage listed = await SendAsync(HttpMethod.Get, string.Format(CONVERSATIONS, theirs.ExecutionId));

        Assert.Equal(HttpStatusCode.NotFound, message.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, conversation.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, started.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, listed.StatusCode);
    }

    [Fact]
    public async Task AMessageOfAnotherOrganizationsReport_CannotBeStopped()
    {
        Seeded theirs = await SeedAsync(_account.OrganizationNamed("other"), WorkflowState.Draft);
        string turnId;
        string conversationId;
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
            conversationId = conversation.Id;
        }

        using HttpResponseMessage theirReport = await SendAsync(HttpMethod.Post, string.Format(CANCEL, theirs.ExecutionId, conversationId, turnId));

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
            string.Format(MESSAGES, run.ExecutionId, await StartAsync(run.ExecutionId)),
            new { message = "Is this right?", place = new { documentId = other.DocumentId, page = 1, quote = "412,618" } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(ReportAgentErrors.DOCUMENT_NOT_FOUND_CODE, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    private async Task<string> StartAsync(string executionId)
    {
        using HttpResponseMessage started = await SendAsync(HttpMethod.Post, string.Format(CONVERSATIONS, executionId));
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        return await IdOfAsync(started);
    }

    private static async Task<string> IdOfAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return body.RootElement.GetProperty("id").GetString()!;
    }

    private bool TurnInFlight(string turnId)
    {
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<UserDataDbContext>().AgentConversationTurns
            .Any(row => row.Id == turnId && (row.Status == AgentConversationTurnStatus.Queued || row.Status == AgentConversationTurnStatus.Running));
    }

    private Task SettledAsync(string turnId)
    {
        return Eventually.UntilAsync(() => !TurnInFlight(turnId), "the stopped message to settle", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, bool asColleague = false)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", asColleague ? _colleagueToken : _accessToken);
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
