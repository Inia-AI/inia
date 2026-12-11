using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>The caller's conversations with Inia about the report of run <paramref name="ExecutionId"/>, newest first.</summary>
public sealed record ListReportAgentConversationsQuery(string OrganizationId, string UserId, string ExecutionId)
    : IRequest<ErrorOr<List<ReportAgentConversationSummaryDto>>>;
