using System.Net;
using System.Text;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.WebApi.ReportAgent;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// The live host's wiring, checked for free on loopback and a port the system picks: it serves
/// Inia's MCP route and refuses a call without a turn token, and it holds the conversation stack a
/// live turn runs through. The runtime address is never called.
/// </summary>
public sealed class ReportAgentEvalHostTests
{
    private const string UNUSED_RUNTIME = "http://127.0.0.1:9/";
    private const string LOOPBACK = "127.0.0.1";
    private const string JSON = "application/json";
    private const string TOOLS_LIST = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";

    [Fact]
    public async Task TheLiveHost_ServesTheMcpRoute_AndRefusesACallWithoutATurnToken()
    {
        await using ReportAgentEvalHost host = await ReportAgentEvalHost.StartLiveAsync(
            UNUSED_RUNTIME, "a-model", LOOPBACK, 0, onEveryAddress: false, TestContext.Current.CancellationToken);
        using var client = new HttpClient { BaseAddress = new Uri($"http://{LOOPBACK}:{host.McpPort}") };

        using HttpResponseMessage response = await client.PostAsync(
            ReportAgentMcp.ROUTE, new StringContent(TOOLS_LIST, Encoding.UTF8, JSON), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotNull(host.Services.GetService<IAgentConversationRunner>());
    }
}
