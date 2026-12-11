using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Starts a new conversation with Inia about the report for the caller; every one they already
/// hold stays, and they can go back to it.
/// </summary>
public sealed record StartReportAgentConversationCommand(string OrganizationId, string UserId, string ExecutionId)
    : IRequest<ErrorOr<ReportAgentConversationSummaryDto>>;
