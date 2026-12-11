using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

public sealed class ListReportAgentConversationsQueryHandler
    : IRequestHandler<ListReportAgentConversationsQuery, ErrorOr<List<ReportAgentConversationSummaryDto>>>
{
    private readonly IUserDataUnitOfWork _userData;
    private readonly IAgentConversationTurns _turns;

    public ListReportAgentConversationsQueryHandler(IUserDataUnitOfWork userData, IAgentConversationTurns turns)
    {
        _userData = userData;
        _turns = turns;
    }

    public async Task<ErrorOr<List<ReportAgentConversationSummaryDto>>> Handle(ListReportAgentConversationsQuery request, CancellationToken cancellationToken)
    {
        if (!await ReportAgentReports.ExistsAsync(_userData, request.OrganizationId, request.ExecutionId, cancellationToken))
        {
            return ReportAgentErrors.ReportNotFound;
        }

        IReadOnlyList<AgentConversationSummary> conversations = await _turns.ListAsync(
            ReportAgentConversation.Scope(request.OrganizationId, request.UserId, request.ExecutionId), cancellationToken);
        return conversations.Select(static summary => new ReportAgentConversationSummaryDto
        {
            Id = summary.Id,
            StartedAt = summary.CreatedAt,
            MessageCount = summary.MessageCount,
            FirstMessage = summary.FirstMessage,
            Answering = summary.Answering,
        }).ToList();
    }
}
