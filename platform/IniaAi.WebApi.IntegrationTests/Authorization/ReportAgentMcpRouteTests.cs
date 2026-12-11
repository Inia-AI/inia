using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Security;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing;
using IniaAi.Testing.DependencyInjection.Mocks;
using IniaAi.WebApi.IntegrationTests.Builders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace IniaAi.WebApi.IntegrationTests.Authorization;

/// <summary>
/// The platform's MCP route on the real API, with a turn started through the report routes and a
/// runtime stand-in that holds the run: the turn's own token lists the tools and proposes, and
/// every other token (a session token, the runtime's, another type, audience or key, an expired
/// one, one without a purpose) gets 401; the turn's token opens no other route; a browser's
/// request is refused; a token naming another organization's run, a removed member and a stopped
/// turn are refused as tool errors, the stopped turn as soon as the stop is answered; and calls
/// sent at the same moment past the last free place of a limit leave exactly one through, each
/// call ending as an answer with a settled audit row.
/// </summary>
public sealed class ReportAgentMcpRouteTests : IAsyncLifetime
{
    private const string MODEL = "us.anthropic.claude-sonnet-5-5";
    private const string SERVER_URL = "http://localhost/mcp/report-agent";
    private const string SIGNING_KEY = "mcp-route-test-signing-key-that-is-long-enough-for-hs256";
    private const string CONVERSATIONS = "api/v1/workflow-reports/{0}/conversations";
    private const string MESSAGES = "api/v1/workflow-reports/{0}/conversations/{1}/messages";
    private const string CANCEL = "api/v1/workflow-reports/{0}/conversations/{1}/messages/{2}/cancel";
    private const string PARAGRAPH_TEXT = "Net capital was $421.6m.";
    private const string SEEDED = "seeded";
    private const int PARALLEL_CALLS = 6;
    private const string LIST_TOOLS = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""";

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
                ["PlatformSettings:AgentRuntime:McpServerUrl"] = SERVER_URL,
                ["PlatformSettings:AgentRuntime:McpTokenSigningKey"] = SIGNING_KEY,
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
            _ = await db.ReportParagraphs.Where(row => _executionIds.Contains(row.Section.WorkflowReport.WorkflowExecutionId!)).ExecuteDeleteAsync();
            _ = await db.ReportSections.Where(row => _executionIds.Contains(row.WorkflowReport.WorkflowExecutionId!)).ExecuteDeleteAsync();
            _ = await db.WorkflowReports.IgnoreQueryFilters().Where(row => _executionIds.Contains(row.WorkflowExecutionId!)).ExecuteDeleteAsync();
            _ = await db.WorkflowExecutions.IgnoreQueryFilters().Where(row => _executionIds.Contains(row.Id)).ExecuteDeleteAsync();
        }

        await _account.DisposeAsync();
    }

    [Fact]
    public async Task ATurnsOwnToken_ListsTheTool_AndProposes_AndTheCallIsAudited()
    {
        Turn turn = await StartTurnAsync(_account.OrganizationId);

        await using McpClient client = await ConnectAsync(turn.Token);
        IList<McpClientTool> tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        CallToolResult result = await client.CallToolAsync(ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, Proposal(turn), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([ReportAgentTools.PROPOSE_PARAGRAPH_EDIT], tools.Select(static tool => tool.Name));
        Assert.NotEqual(true, result.IsError);
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        ReportProposalItem item = await db.ReportProposalItems.AsNoTracking().SingleAsync(row => row.Set!.TurnId == turn.TurnId, TestContext.Current.CancellationToken);
        Assert.Equal(turn.ParagraphId, item.TargetId);
        ReportAgentToolCall audit = await db.ReportAgentToolCalls.AsNoTracking().SingleAsync(row => row.TurnId == turn.TurnId, TestContext.Current.CancellationToken);
        Assert.Equal((_account.OrganizationId, ReportAgentToolCall.OK, item.Id), (audit.OrganizationId, audit.Outcome, audit.ProposalItemId));
    }

    [Fact]
    public async Task EveryTokenButTheTurnsOwn_Gets401()
    {
        Turn turn = await StartTurnAsync(_account.OrganizationId);
        JwtSettings jwt = _api.CurrentScope.ServiceProvider.GetRequiredService<IOptions<JwtSettings>>().Value;

        Dictionary<string, string> tokens = new()
        {
            ["session"] = _accessToken,
            ["runtime auth"] = "test-runtime-token",
            ["session key"] = Forge(turn, jwt.SecretKey, jwt.Issuer),
            ["another type"] = Forge(turn, SIGNING_KEY, jwt.Issuer, type: "at+jwt"),
            ["another audience"] = Forge(turn, SIGNING_KEY, jwt.Issuer, audience: "http://localhost/api"),
            ["another issuer"] = Forge(turn, SIGNING_KEY, "https://elsewhere.example"),
            ["expired"] = Forge(turn, SIGNING_KEY, jwt.Issuer, expires: DateTime.UtcNow.AddMinutes(-5)),
            ["no purpose"] = Forge(turn, SIGNING_KEY, jwt.Issuer, purpose: null),
            ["another purpose"] = Forge(turn, SIGNING_KEY, jwt.Issuer, purpose: "editor"),
            ["no turn"] = Forge(turn, SIGNING_KEY, jwt.Issuer, withTurn: false),
            ["unsigned"] = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                TokenType = PlatformMcpToken.TYPE,
                Issuer = jwt.Issuer,
                Audience = SERVER_URL,
                Expires = DateTime.UtcNow.AddMinutes(5),
            }),
        };

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(Forge(turn, SIGNING_KEY, jwt.Issuer))).StatusCode);
        foreach ((string name, string token) in tokens)
        {
            using HttpResponseMessage response = await PostAsync(token);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{name}: {response.StatusCode}");
        }

        using HttpResponseMessage none = await PostAsync(token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
    }

    [Fact]
    public async Task TheTurnsToken_OpensNoOtherRoute_AndABrowsersRequestOrAGetIsRefused()
    {
        Turn turn = await StartTurnAsync(_account.OrganizationId);

        using var other = new HttpRequestMessage(HttpMethod.Get, string.Format(CONVERSATIONS, turn.ExecutionId));
        other.Headers.Authorization = new AuthenticationHeaderValue("Bearer", turn.Token);
        other.Headers.Add("X-Tenant-Id", _account.OrganizationId);
        using HttpResponseMessage otherRoute = await _api.Client.SendAsync(other, TestContext.Current.CancellationToken);
        using HttpResponseMessage browser = await PostAsync(turn.Token, origin: "https://evil.example");
        using var get = new HttpRequestMessage(HttpMethod.Get, ReportAgentMcpPath);
        get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", turn.Token);
        using HttpResponseMessage getResponse = await _api.Client.SendAsync(get, TestContext.Current.CancellationToken);
        using HttpResponseMessage tooLarge = await PostAsync(turn.Token, body: new string(' ', ReportAgentToolLimits.REQUEST_BODY_BYTES + 1) + LIST_TOOLS);

        Assert.Equal(HttpStatusCode.Unauthorized, otherRoute.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, browser.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, getResponse.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
    }

    [Fact]
    public async Task ATokenNamingAnotherOrganizationsRun_IsRefused_AndWritesNothingThere()
    {
        Turn mine = await StartTurnAsync(_account.OrganizationId);
        (string theirExecutionId, string theirParagraphId) = await SeedAsync(_account.OrganizationNamed("other"));
        Turn theirs = mine with { ExecutionId = theirExecutionId, ParagraphId = theirParagraphId };
        var subject = new PlatformMcpTokenSubject(_account.User.Id, theirExecutionId, mine.ConversationId, mine.TurnId, ReportAgentConversation.PURPOSE);
        string crossed = _api.CurrentScope.ServiceProvider.GetRequiredService<IPlatformMcpTokens>().Mint(subject, TimeSpan.FromMinutes(10));

        await using McpClient client = await ConnectAsync(crossed);
        CallToolResult result = await client.CallToolAsync(ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, Proposal(theirs), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        Assert.StartsWith(ReportAgentToolErrors.TURN_CLOSED + ":", Text(result), StringComparison.Ordinal);
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        Assert.False(await db.ReportProposalItems.AnyAsync(row => row.Set!.WorkflowExecutionId == theirExecutionId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ARemovedMember_AndAStoppedTurn_AreRefusedAsToolErrors_TheStoppedTurnAtOnce()
    {
        Turn turn = await StartTurnAsync(_account.OrganizationId);
        await using McpClient client = await ConnectAsync(turn.Token);

        await SetMembershipAsync(active: false);
        CallToolResult removed = await client.CallToolAsync(ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, Proposal(turn), cancellationToken: TestContext.Current.CancellationToken);
        await SetMembershipAsync(active: true);
        using HttpResponseMessage cancelled = await SendAsync(HttpMethod.Post, string.Format(CANCEL, turn.ExecutionId, turn.ConversationId, turn.TurnId));
        CallToolResult stopped = await client.CallToolAsync(ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, Proposal(turn), cancellationToken: TestContext.Current.CancellationToken);

        Assert.StartsWith(ReportAgentToolErrors.ACCESS_ENDED + ":", Text(removed), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.StartsWith(ReportAgentToolErrors.TURN_CLOSED + ":", Text(stopped), StringComparison.Ordinal);
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        Assert.False(await db.ReportProposalItems.AnyAsync(row => row.Set!.TurnId == turn.TurnId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ProposalsSentAtOnce_PastTheTurnsLastFreePlace_RecordOnlyOne()
    {
        Turn turn = await StartTurnAsync(_account.OrganizationId);
        await AddAuditRowsAsync(turn, ReportAgentToolLimits.PARAGRAPH_PROPOSALS_PER_TURN - 1);
        await using McpClient client = await ConnectAsync(turn.Token);

        CallToolResult[] results = await CallAtOnceAsync(client, turn, PARALLEL_CALLS);

        Assert.Single(results, static result => result.IsError != true);
        Assert.All(results.Where(static result => result.IsError == true), static result => Assert.StartsWith(ReportAgentToolErrors.BUDGET_USED + ":", Text(result), StringComparison.Ordinal));
        List<ReportAgentToolCall> calls = await CallsOfAsync(turn);
        Assert.Equal(ReportAgentToolLimits.PARAGRAPH_PROPOSALS_PER_TURN, calls.Count(static call => call.Outcome == ReportAgentToolCall.OK && !call.Repeated));
        Assert.Equal(PARALLEL_CALLS, calls.Count(static call => call.ParagraphId != SEEDED));
        Assert.DoesNotContain(calls, static call => call.Outcome == ReportAgentToolCall.PENDING);
    }

    [Fact]
    public async Task CallsSentAtOnce_PastTheOrganizationsLastFreePlaceInTheMinute_LetOnlyOneThrough()
    {
        Turn busy = await StartTurnAsync(_account.OrganizationId);
        await AddAuditRowsAsync(busy, ReportAgentToolLimits.CALLS_PER_ORGANIZATION_PER_MINUTE - 1);
        Turn turn = await StartTurnAsync(_account.OrganizationId);
        await using McpClient client = await ConnectAsync(turn.Token);

        CallToolResult[] results = await CallAtOnceAsync(client, turn, PARALLEL_CALLS);

        Assert.Single(results, static result => result.IsError != true);
        Assert.All(results.Where(static result => result.IsError == true), static result => Assert.StartsWith(ReportAgentToolErrors.RATE_LIMITED + ":", Text(result), StringComparison.Ordinal));
        List<ReportAgentToolCall> calls = await CallsOfAsync(turn);
        Assert.Equal(PARALLEL_CALLS, calls.Count);
        Assert.DoesNotContain(calls, static call => call.Outcome == ReportAgentToolCall.PENDING);
    }

    [Fact]
    public async Task FirstProposalsSentAtOnce_EachEndAsAnAnswer_AndAreAudited()
    {
        Turn turn = await StartTurnAsync(_account.OrganizationId);
        await using McpClient client = await ConnectAsync(turn.Token);

        CallToolResult[] results = await CallAtOnceAsync(client, turn, PARALLEL_CALLS);

        Assert.Contains(results, static result => result.IsError != true);
        Assert.All(results.Where(static result => result.IsError == true), static result => Assert.StartsWith(ReportProposalErrors.BUSY + ":", Text(result), StringComparison.Ordinal));
        List<ReportAgentToolCall> calls = await CallsOfAsync(turn);
        Assert.Equal(PARALLEL_CALLS, calls.Count);
        Assert.All(calls, static call => Assert.Contains(call.Outcome, new[] { ReportAgentToolCall.OK, ReportProposalErrors.BUSY }));
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = await db.ReportProposalSets.SingleAsync(row => row.TurnId == turn.TurnId, TestContext.Current.CancellationToken);
    }

    private static async Task<CallToolResult[]> CallAtOnceAsync(McpClient client, Turn turn, int count)
    {
        return await Task.WhenAll(Enumerable.Range(0, count).Select(index =>
            client.CallToolAsync(ReportAgentTools.PROPOSE_PARAGRAPH_EDIT, Proposal(turn, $"<p>Net capital was $421.6m, up {index + 1}%.</p>"), cancellationToken: TestContext.Current.CancellationToken).AsTask()));
    }

    private async Task<List<ReportAgentToolCall>> CallsOfAsync(Turn turn)
    {
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        return await db.ReportAgentToolCalls.AsNoTracking().Where(row => row.TurnId == turn.TurnId).ToListAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Calls the turn has already made, each a proposal recorded within the minute.</summary>
    private async Task AddAuditRowsAsync(Turn turn, int count)
    {
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        db.ReportAgentToolCalls.AddRange(Enumerable.Range(0, count).Select(_ => new ReportAgentToolCall
        {
            OrganizationId = _account.OrganizationId,
            WorkflowExecutionId = turn.ExecutionId,
            ConversationId = turn.ConversationId,
            TurnId = turn.TurnId,
            UserId = turn.UserId,
            Tool = ReportAgentTools.PROPOSE_PARAGRAPH_EDIT,
            Outcome = ReportAgentToolCall.OK,
            ParagraphId = SEEDED,
        }));
        _ = await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private string ReportAgentMcpPath => new Uri(SERVER_URL).AbsolutePath;

    private async Task<McpClient> ConnectAsync(string token)
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(_api.Client.BaseAddress!, ReportAgentMcpPath),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
            },
            _api.Client,
            ownsHttpClient: false);
        return await McpClient.CreateAsync(transport, cancellationToken: TestContext.Current.CancellationToken);
    }

    private async Task<HttpResponseMessage> PostAsync(string? token, string? origin = null, string body = LIST_TOOLS)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ReportAgentMcpPath)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        return await _api.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static string Forge(
        Turn turn,
        string key,
        string issuer,
        string type = PlatformMcpToken.TYPE,
        string audience = SERVER_URL,
        DateTime? expires = null,
        string? purpose = ReportAgentConversation.PURPOSE,
        bool withTurn = true)
    {
        var claims = new Dictionary<string, object>
        {
            [PlatformMcpToken.USER_CLAIM] = turn.UserId,
            [PlatformMcpToken.EXECUTION_CLAIM] = turn.ExecutionId,
            [PlatformMcpToken.CONVERSATION_CLAIM] = turn.ConversationId,
        };
        if (withTurn)
        {
            claims[PlatformMcpToken.TURN_CLAIM] = turn.TurnId;
        }

        if (purpose is not null)
        {
            claims[PlatformMcpToken.PURPOSE_CLAIM] = purpose;
        }

        DateTime until = expires ?? DateTime.UtcNow.AddMinutes(10);
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            TokenType = type,
            Issuer = issuer,
            Audience = audience,
            IssuedAt = until.AddMinutes(-15),
            NotBefore = until.AddMinutes(-15),
            Expires = until,
            Claims = claims,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256),
        });
    }

    private static Dictionary<string, object?> Proposal(Turn turn, string newText = "<p>Net capital was $421.6m, up 8%.</p>")
    {
        return new Dictionary<string, object?>
        {
            ["paragraphId"] = turn.ParagraphId,
            ["baseSha256"] = ReportParagraphWriter.BaseOf(PARAGRAPH_TEXT),
            ["newText"] = newText,
            ["explanation"] = "Added the growth rate the analyst asked for.",
        };
    }

    private static string Text(CallToolResult result)
    {
        return Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
    }

    /// <summary>A completed run of <paramref name="organizationId"/> with one paragraph, and a running turn of the analyst's on it, with the token its start request carried.</summary>
    private async Task<Turn> StartTurnAsync(string organizationId)
    {
        (string executionId, string paragraphId) = await SeedAsync(organizationId);
        string conversationId = await IdOfAsync(await SendAsync(HttpMethod.Post, string.Format(CONVERSATIONS, executionId), tenant: organizationId));
        using HttpResponseMessage sent = await SendAsync(HttpMethod.Post, string.Format(MESSAGES, executionId, conversationId), new { message = "Add the growth rate." }, organizationId);
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
        string turnId = await IdOfAsync(sent);
        await Eventually.UntilAsync(() => TurnIs(turnId, AgentConversationTurnStatus.Running), "the turn to run", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        AgentRunStartRequest start = _runtime.StartRequests.Last(request => request.Prompt.Contains("Add the growth rate.", StringComparison.Ordinal) && Claim(request.RunToken, PlatformMcpToken.TURN_CLAIM) == turnId);
        Assert.Equal(SERVER_URL, start.McpServerUrl);
        return new Turn(_account.User.Id, executionId, conversationId, turnId, paragraphId, start.RunToken!);
    }

    private static string? Claim(string? token, string claim)
    {
        return token is null ? null : new JsonWebToken(token).TryGetClaim(claim, out System.Security.Claims.Claim? found) ? found.Value : null;
    }

    private bool TurnIs(string turnId, AgentConversationTurnStatus status)
    {
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<UserDataDbContext>().AgentConversationTurns.Any(row => row.Id == turnId && row.Status == status);
    }

    private async Task SetMembershipAsync(bool active)
    {
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = await db.UserOrganizations
            .Where(row => row.UserId == _account.User.Id && row.OrganizationId == _account.OrganizationId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.IsActive, active), TestContext.Current.CancellationToken);
    }

    private static async Task<string> IdOfAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return body.RootElement.GetProperty("id").GetString()!;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, string? tenant = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        request.Headers.Add("X-Tenant-Id", tenant ?? _account.OrganizationId);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await _api.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private async Task<(string ExecutionId, string ParagraphId)> SeedAsync(string organizationId)
    {
        using IServiceScope scope = _api.CurrentScope.ServiceProvider.CreateScope();
        UserDataDbContext db = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        var execution = new WorkflowExecution { OrganizationId = organizationId, UserId = _account.User.Id, Title = "MCP route test", WorkflowState = WorkflowState.Draft, JobId = Guid.NewGuid().ToString("N") };
        var report = new WorkflowReport { OrganizationId = organizationId, UserId = _account.User.Id, WorkflowExecution = execution, Title = "MCP route test" };
        var section = new ReportSection { WorkflowReport = report, Title = "Capital" };
        var paragraph = new ReportParagraph { Section = section, Title = "Capital", Content = PARAGRAPH_TEXT };
        db.AddRange(execution, report, section, paragraph);
        _ = await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _executionIds.Add(execution.Id);
        return (execution.Id, paragraph.Id);
    }

    private sealed record Turn(string UserId, string ExecutionId, string ConversationId, string TurnId, string ParagraphId, string Token);
}
