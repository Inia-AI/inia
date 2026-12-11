using ErrorOr;
using IniaAi.Application.Common.Dispatching;

namespace IniaAi.Application.ReportAgent;

/// <summary>The analyst undoes accepted set <paramref name="SetId"/> of the report of run <paramref name="ExecutionId"/>.</summary>
public sealed record RestoreReportProposalSetCommand(
    string OrganizationId,
    string UserId,
    string ExecutionId,
    string SetId) : IRequest<ErrorOr<Success>>;
