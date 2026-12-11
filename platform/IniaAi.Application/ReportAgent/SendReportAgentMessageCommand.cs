using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.WebApi.Contracts.Requests.WorkflowReports;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>A message to Inia in one of the caller's conversations about the completed report of run <paramref name="ExecutionId"/>.</summary>
public sealed record SendReportAgentMessageCommand(
    string OrganizationId,
    string UserId,
    string ExecutionId,
    string ConversationId,
    SendReportAgentMessageRequest Request) : IRequest<ErrorOr<ReportAgentTurnDto>>;
