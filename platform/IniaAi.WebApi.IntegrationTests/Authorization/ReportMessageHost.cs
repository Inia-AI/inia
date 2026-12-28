using System.Collections.Concurrent;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Testing.DependencyInjection.Mocks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IniaAi.WebApi.IntegrationTests.Authorization;

/// <summary>
/// Makes a test host run Inia's report messages, which test hosts do not by default. A host that
/// runs them starts every waiting message in the shared database, whichever test sent it, so the
/// test classes that opt in share <see cref="COLLECTION"/> and stop their host when they end: at
/// most one such host runs at a time, and it stops the messages it started before the next starts.
/// </summary>
public static class ReportMessageHost
{
    public const string COLLECTION = "Hosts that run Inia's report messages";

    private static readonly TimeSpan _pollInterval = TimeSpan.FromMilliseconds(50);

    public static void RunReportMessages(this IServiceCollection services)
    {
        _ = services.Replace(ServiceDescriptor.Singleton(new AgentConversationHostPurposes([ReportAgentConversation.PURPOSE])));
    }

    /// <summary>
    /// A runtime stand-in that accepts every run and holds it running until it is cancelled, then
    /// reads it as cancelled, as the runtime does. A stand-in that still answered running after a
    /// cancel would make every stop wait out the settle probes.
    /// </summary>
    public static StubAgentRuntimeClient HoldingRuntime()
    {
        var cancelled = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        return new StubAgentRuntimeClient
        {
            OnStartRun = static request => Monitor(request.ExecutionId, AgentRunStatus.Running),
            OnGetRun = id => Monitor(id, cancelled.ContainsKey(id) ? AgentRunStatus.Cancelled : AgentRunStatus.Running),
            OnCancelRun = id =>
            {
                cancelled[id] = true;
                return Monitor(id, AgentRunStatus.Cancelled);
            },
        };
    }

    private static AgentRunMonitor Monitor(string executionId, AgentRunStatus status)
    {
        return new AgentRunMonitor { ExecutionId = executionId, Status = status, PollInterval = _pollInterval };
    }
}
