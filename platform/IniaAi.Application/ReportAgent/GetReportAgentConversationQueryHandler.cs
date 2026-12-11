using ErrorOr;
using IniaAi.Application.Common.Capabilities;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// One of the caller's conversations about the report, every message in order; empty before its
/// first message. Another user's conversation is not found. Readable while Inia is off, so the
/// history stays.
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
        AgentConversation? conversation = await _turns.FindAsync(
            ReportAgentConversation.Scope(request.OrganizationId, request.UserId, request.ExecutionId), request.ConversationId, cancellationToken);
        if (conversation is null)
        {
            return await ReportAgentReports.ExistsAsync(_userData, request.OrganizationId, request.ExecutionId, cancellationToken)
                ? AgentConversationErrors.NotFound
                : ReportAgentErrors.ReportNotFound;
        }

        List<AgentConversationTurn> turns = await _userData.Repository<AgentConversationTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.ConversationId == conversation.Id)
            .OrderBy(static row => row.Number)
            .ToListAsync(cancellationToken);

        return new ReportAgentConversationDto
        {
            Id = conversation.Id,
            ExecutionId = request.ExecutionId,
            Enabled = _inia.IsOn,
            Turns = await _views.ViewsAsync(conversation, turns, cancellationToken),
        };
    }
}
