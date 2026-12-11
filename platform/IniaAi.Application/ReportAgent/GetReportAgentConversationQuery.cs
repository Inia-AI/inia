using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>One of the caller's conversations with Inia about the report of run <paramref name="ExecutionId"/>.</summary>
public sealed record GetReportAgentConversationQuery(string OrganizationId, string UserId, string ExecutionId, string ConversationId)
    : IRequest<ErrorOr<ReportAgentConversationDto>>;
