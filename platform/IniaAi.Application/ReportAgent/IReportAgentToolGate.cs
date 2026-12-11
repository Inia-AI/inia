namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The organization's lock over its platform tool calls' places under the limits
/// (<see cref="ReportAgentToolLimits"/>). <see cref="HoldAsync"/> runs a short piece of work, which
/// counts the audit rows and writes the call's own, in one transaction that holds the lock, so two
/// calls at the same moment never both take the last place. A call waits for the lock; the tool
/// itself runs after it is released.
/// </summary>
public interface IReportAgentToolGate
{
    Task<T> HoldAsync<T>(string organizationId, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}
