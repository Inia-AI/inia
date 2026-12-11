using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.WebApi.Contracts.Requests.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>The analyst accepts set <paramref name="SetId"/> of the report of run <paramref name="ExecutionId"/>.</summary>
public sealed record AcceptReportProposalSetCommand(
    string OrganizationId,
    string UserId,
    string ExecutionId,
    string SetId,
    AcceptReportProposalSetRequest Request) : IRequest<ErrorOr<Success>>;
