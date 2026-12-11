using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Specifications.WorkflowExecutions;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Records a turn that runs without a run, proposes each item through <see cref="ProposeParagraphEditCommand"/>
/// against the paragraph's current base, and settles the turn: completed with a fixed answer when
/// every item is recorded, failed with the first refusal otherwise.
/// </summary>
public sealed class SeedReportProposalSetCommandHandler : IRequestHandler<SeedReportProposalSetCommand, ErrorOr<ReportAgentTurnDto>>
{
    public const string MODEL_ID = "test-hook";
    public const string ANSWER = "I propose the changes marked in the report. This answer was seeded with no model call.";

    private readonly IUserDataUnitOfWork _userData;
    private readonly IAgentConversationTurns _turns;
    private readonly ISender _sender;
    private readonly ReportAgentTurnViews _views;

    public SeedReportProposalSetCommandHandler(IUserDataUnitOfWork userData, IAgentConversationTurns turns, ISender sender, ReportAgentTurnViews views)
    {
        _userData = userData;
        _turns = turns;
        _sender = sender;
        _views = views;
    }

    public async Task<ErrorOr<ReportAgentTurnDto>> Handle(SeedReportProposalSetCommand request, CancellationToken cancellationToken)
    {
        WorkflowExecution? execution = await _userData.Repository<WorkflowExecution>()
            .GetAll()
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == request.ExecutionId && row.OrganizationId == request.OrganizationId, cancellationToken);
        if (execution is null)
        {
            return ReportAgentErrors.ReportNotFound;
        }

        if (!execution.HasCompleted())
        {
            return ReportAgentErrors.NotCompleted;
        }

        ErrorOr<AgentConversation> opened = await _turns.StartNewAsync(
            ReportAgentConversation.Scope(request.OrganizationId, request.UserId, request.ExecutionId), cancellationToken);
        if (opened.IsError)
        {
            return opened.Errors;
        }

        AgentConversation conversation = opened.Value;
        IQueryable<AgentConversationTurn> turns = _userData.Repository<AgentConversationTurn>().GetAll().Where(row => row.ConversationId == conversation.Id);
        int number = (await turns.MaxAsync(static row => (int?)row.Number, cancellationToken) ?? 0) + 1;
        DateTime now = DateTime.UtcNow;
        var turn = new AgentConversationTurn
        {
            ConversationId = conversation.Id,
            UserId = request.UserId,
            Number = number,
            UserMessage = request.Request.Message,
            ModelId = MODEL_ID,
            Status = AgentConversationTurnStatus.Running,
            DispatchedAt = now,
            StartedAt = now,
        };
        _userData.Repository<AgentConversationTurn>().Add(turn);
        _ = await _userData.CompleteAsync(cancellationToken);

        Error? refused = null;
        foreach (SeedReportProposalItem item in request.Request.Items)
        {
            string? content = await _userData.Repository<ReportParagraph>()
                .GetAll(new ReportParagraphByIdSpec(item.ParagraphId, request.ExecutionId, request.OrganizationId))
                .AsNoTracking()
                .Select(static row => row.Content)
                .FirstOrDefaultAsync(cancellationToken);
            ErrorOr<ProposeParagraphEditResult> proposed = await _sender.Send(
                new ProposeParagraphEditCommand(
                    request.OrganizationId,
                    request.ExecutionId,
                    turn.Id,
                    item.ParagraphId,
                    ReportParagraphWriter.BaseOf(content),
                    item.NewText,
                    item.Explanation,
                    item.Sources),
                cancellationToken);
            if (proposed.IsError)
            {
                refused = proposed.FirstError;
                break;
            }
        }

        turn.Status = refused is null ? AgentConversationTurnStatus.Completed : AgentConversationTurnStatus.Failed;
        turn.AnswerMarkdown = refused is null ? ANSWER : null;
        turn.Error = refused?.Description;
        turn.CompletedAt = DateTime.UtcNow;
        _ = await _userData.CompleteAsync(cancellationToken);
        if (refused is Error error)
        {
            return error;
        }

        return (await _views.ViewsAsync(conversation, [turn], cancellationToken))[0];
    }
}
