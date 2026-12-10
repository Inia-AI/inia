using ErrorOr;
using IniaAi.Application.Common.Capabilities;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The report's conversation, every message in order; empty before the first message. Readable
/// while Inia is off, so the history stays.
/// </summary>
public sealed class GetReportAgentConversationQueryHandler
    : IRequestHandler<GetReportAgentConversationQuery, ErrorOr<ReportAgentConversationDto>>
{
    private readonly IUserDataUnitOfWork _userData;
    private readonly IAgentConversationTurns _turns;
    private readonly ReportAgentTurnViews _views;
    private readonly IniaCapability _inia;

    public GetReportAgentConversationQueryHandler(IUserDataUnitOfWork userData, IAgentConversationTurns turns, ReportAgentTurnViews views, IniaCapability inia)
    {
        _userData = userData;
        _turns = turns;
        _views = views;
        _inia = inia;
    }

    public async Task<ErrorOr<ReportAgentConversationDto>> Handle(GetReportAgentConversationQuery request, CancellationToken cancellationToken)
    {
        bool exists = await _userData.Repository<WorkflowReport>()
            .GetAll()
            .AnyAsync(row => row.WorkflowExecutionId == request.ExecutionId && row.OrganizationId == request.OrganizationId, cancellationToken);
        if (!exists)
        {
            return ReportAgentErrors.ReportNotFound;
        }

        AgentConversation? conversation = await _turns.FindSharedAsync(
            request.OrganizationId, request.UserId, ReportAgentConversation.PURPOSE, request.ExecutionId, cancellationToken);
        List<AgentConversationTurn> turns = conversation is null
            ? []
            : await _userData.Repository<AgentConversationTurn>()
                .GetAll()
                .AsNoTracking()
                .Where(row => row.ConversationId == conversation.Id)
                .OrderBy(static row => row.Number)
                .ToListAsync(cancellationToken);

        return new ReportAgentConversationDto
        {
            ExecutionId = request.ExecutionId,
            Enabled = _inia.IsOn,
            Turns = conversation is null ? [] : await _views.ViewsAsync(conversation, turns, cancellationToken),
        };
    }
}
