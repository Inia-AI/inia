using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Opens a new, empty conversation for the caller, or returns their newest when it has no message
/// yet. Refused while a message of any of their conversations about the report waits or runs.
/// </summary>
public sealed class StartReportAgentConversationCommandHandler
    : IRequestHandler<StartReportAgentConversationCommand, ErrorOr<ReportAgentConversationSummaryDto>>
{
    private readonly IUserDataUnitOfWork _userData;
    private readonly IAgentConversationTurns _turns;

    public StartReportAgentConversationCommandHandler(IUserDataUnitOfWork userData, IAgentConversationTurns turns)
    {
        _userData = userData;
        _turns = turns;
    }

    public async Task<ErrorOr<ReportAgentConversationSummaryDto>> Handle(StartReportAgentConversationCommand request, CancellationToken cancellationToken)
    {
        if (!await ReportAgentReports.ExistsAsync(_userData, request.OrganizationId, request.ExecutionId, cancellationToken))
        {
            return ReportAgentErrors.ReportNotFound;
        }

        ErrorOr<AgentConversation> started = await _turns.StartNewAsync(
            ReportAgentConversation.Scope(request.OrganizationId, request.UserId, request.ExecutionId), cancellationToken);
        return started.Then(static conversation => new ReportAgentConversationSummaryDto { Id = conversation.Id, StartedAt = conversation.CreatedAt });
    }
}
