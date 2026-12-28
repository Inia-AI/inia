using System.Globalization;
using System.Security.Cryptography;
using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.RunDocuments;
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
/// against the paragraph's current base, proposes each workbook through
/// <see cref="ProposeWorkbookEditCommand"/> against the workbook's current base and ends one round
/// with the edited files in out/ (<see cref="ReportFigureGate"/>), and settles the turn: completed
/// with a fixed answer when every item is recorded, failed with the first refusal otherwise. A
/// workbook whose file fails the check stays in the set with its findings.
/// </summary>
public sealed class SeedReportProposalSetCommandHandler : IRequestHandler<SeedReportProposalSetCommand, ErrorOr<ReportAgentTurnDto>>
{
    public const string MODEL_ID = "test-hook";
    public const string ANSWER = "I propose the changes marked in the report. This answer was seeded with no model call.";
    private const string SEEDED_PATH = "seeded-{0}.xlsx";

    private readonly IUserDataUnitOfWork _userData;
    private readonly IAgentConversationTurns _turns;
    private readonly ISender _sender;
    private readonly ReportAgentTurnViews _views;
    private readonly RunDocumentStager _documents;
    private readonly ReportFigureGate _gate;

    public SeedReportProposalSetCommandHandler(
        IUserDataUnitOfWork userData,
        IAgentConversationTurns turns,
        ISender sender,
        ReportAgentTurnViews views,
        RunDocumentStager documents,
        ReportFigureGate gate)
    {
        _userData = userData;
        _turns = turns;
        _sender = sender;
        _views = views;
        _documents = documents;
        _gate = gate;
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

        if (refused is null && request.Request.Workbooks.Count > 0)
        {
            refused = await SeedWorkbooksAsync(request, turn, cancellationToken);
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

    /// <summary>Proposes each workbook with its file at a path of its own under out/, then ends the round with those files.</summary>
    private async Task<Error?> SeedWorkbooksAsync(SeedReportProposalSetCommand request, AgentConversationTurn turn, CancellationToken cancellationToken)
    {
        var outFiles = new List<AgentRunRecarriedFile>();
        foreach ((SeedReportProposalWorkbook workbook, int index) in request.Request.Workbooks.Select(static (workbook, index) => (workbook, index)))
        {
            byte[] file;
            try
            {
                file = Convert.FromBase64String(workbook.FileBase64);
            }
            catch (FormatException)
            {
                return ReportProposalErrors.InputInvalid("fileBase64", "is not base64");
            }

            RunDocument? original = await ProposeWorkbookEditCommandHandler.WorkbookAsync(
                _documents, request.OrganizationId, request.ExecutionId, workbook.WorkbookId, cancellationToken);
            string? baseSha256 = original is null ? null : await _documents.Sha256Async(original, cancellationToken);
            string path = string.Format(CultureInfo.InvariantCulture, SEEDED_PATH, index + 1);
            ErrorOr<ProposeWorkbookEditResult> proposed = await _sender.Send(
                new ProposeWorkbookEditCommand(
                    request.OrganizationId,
                    request.ExecutionId,
                    turn.Id,
                    workbook.WorkbookId,
                    baseSha256 ?? string.Empty,
                    ReportAgentTools.OUT_FOLDER + path,
                    workbook.Cells,
                    workbook.Explanation,
                    workbook.ParagraphIds),
                cancellationToken);
            if (proposed.IsError)
            {
                return proposed.FirstError;
            }

            outFiles.Add(new AgentRunRecarriedFile(path, file, Convert.ToHexStringLower(SHA256.HashData(file))));
        }

        _ = await _gate.ReviewAsync(
            turn, request.OrganizationId, request.ExecutionId, new AgentConversationRound(1, IsLastRound: true, ANSWER, outFiles), cancellationToken);
        return null;
    }
}
