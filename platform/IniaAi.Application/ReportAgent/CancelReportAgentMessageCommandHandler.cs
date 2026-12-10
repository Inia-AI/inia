using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

public sealed class CancelReportAgentMessageCommandHandler : IRequestHandler<CancelReportAgentMessageCommand, ErrorOr<Success>>
{
    private readonly IUserDataUnitOfWork _userData;
    private readonly IAgentConversationTurns _turns;

    public CancelReportAgentMessageCommandHandler(IUserDataUnitOfWork userData, IAgentConversationTurns turns)
    {
        _userData = userData;
        _turns = turns;
    }

    public async Task<ErrorOr<Success>> Handle(CancelReportAgentMessageCommand request, CancellationToken cancellationToken)
    {
        AgentConversation? conversation = await _turns.FindSharedAsync(
            request.OrganizationId, request.UserId, ReportAgentConversation.PURPOSE, request.ExecutionId, cancellationToken);
        bool ofThisReport = conversation is not null && await _userData.Repository<AgentConversationTurn>()
            .GetAll()
            .AnyAsync(row => row.Id == request.TurnId && row.ConversationId == conversation.Id, cancellationToken);
        if (!ofThisReport)
        {
            return AgentConversationErrors.NotFound;
        }

        return await _turns.CancelAsync(
            new AgentConversationTurnKey(request.OrganizationId, request.UserId, ReportAgentConversation.PURPOSE, request.TurnId)
            {
                IsAdmin = request.CallerIsAdmin,
            },
            cancellationToken);
    }
}
