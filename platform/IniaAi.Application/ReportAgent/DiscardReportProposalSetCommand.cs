using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>The analyst discards set <paramref name="SetId"/> of the report of run <paramref name="ExecutionId"/>.</summary>
public sealed record DiscardReportProposalSetCommand(
    string OrganizationId,
    string UserId,
    string ExecutionId,
    string SetId) : IRequest<ErrorOr<Success>>;
