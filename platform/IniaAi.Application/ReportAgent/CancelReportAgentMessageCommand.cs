using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>Stops a message to Inia that waits or runs: the sender's own, or any for an admin.</summary>
public sealed record CancelReportAgentMessageCommand(string OrganizationId, string UserId, string ExecutionId, string TurnId)
    : IRequest<ErrorOr<Success>>
{
    /// <summary>The caller holds Admin or SuperAdmin, and may stop any sender's message.</summary>
    public bool CallerIsAdmin { get; init; }
}
