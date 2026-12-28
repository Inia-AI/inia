using System.Globalization;
using System.Text.Json;
using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.RunDocuments;
using IniaAi.Common;
using IniaAi.Common.Enums;
using IniaAi.Common.Extensions;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Checks a <c>propose_workbook_edit</c> call and records it in the request's set as a workbook
/// item: an output workbook (.xlsx or .xlsm) of this run that the report's reader sees, a base equal
/// to the SHA-256 of its stored current version, a path under out/, the changed cells, an
/// explanation that fits, and quoting paragraphs of kind Paragraph of this report. The file itself
/// is read and checked when the round ends (<see cref="ReportWorkbookGate"/>). A later call for the
/// same workbook replaces the item, and keeps an item whose file passed its check inside the new one
/// until the new file passes (<see cref="ReportWorkbookProposal.Earlier"/>); the same call twice writes nothing. A call may not drop a cell an earlier message of the draft changed, since the draft's
/// paragraphs may quote it: it lists the cell, or names it as withdrawn, or is refused with
/// <see cref="ReportProposalErrors.CellsLeftOut"/> and leaves the item and its file as they were.
/// A cell named as withdrawn that the draft does not change is refused too.
/// The cells a message added itself it may drop in a later call. Calls of one turn that collide on
/// the set's or the item's unique index try again, and one still colliding after
/// <see cref="ATTEMPTS"/> tries gets <see cref="ReportProposalErrors.Busy"/>.
/// </summary>
public sealed class ProposeWorkbookEditCommandHandler
    : IRequestHandler<ProposeWorkbookEditCommand, ErrorOr<ProposeWorkbookEditResult>>
{
    private const string RECORDED = "OK: recorded. The draft now changes {0}. When you answer, the platform checks {1}, so keep the file there. A later call for this workbook replaces this proposal.";
    private const string WITHDRAWN_CELLS = "withdrawnCells";
    private const int ATTEMPTS = 3;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private readonly IUserDataUnitOfWork _userData;
    private readonly RunDocumentStager _documents;
    private readonly ReportPendingWorkbooks _pending;

    public ProposeWorkbookEditCommandHandler(IUserDataUnitOfWork userData, RunDocumentStager documents, ReportPendingWorkbooks pending)
    {
        _userData = userData;
        _documents = documents;
        _pending = pending;
    }

    /// <summary>The media types of a workbook Inia may change.</summary>
    public static IReadOnlySet<string> WorkbookContentTypes { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        MediaType.ApplicationVndOpenXmlFormatsOfficeDocumentSpreadsheetMlSheet.ToContentType(),
        MediaType.ApplicationVndMsExcelSheetMacroEnabled12.ToContentType(),
    };

    public async Task<ErrorOr<ProposeWorkbookEditResult>> Handle(ProposeWorkbookEditCommand request, CancellationToken cancellationToken)
    {
        if (CheckInput(request) is Error invalid)
        {
            return invalid;
        }

        var replacedFiles = new List<string>();
        ErrorOr<ProposeWorkbookEditResult> result;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                result = await ProposeAsync(request, replacedFiles, cancellationToken);
                break;
            }
            catch (DbUpdateException)
            {
                _userData.ClearChangeTracker();
                if (attempt == ATTEMPTS)
                {
                    return ReportProposalErrors.Busy;
                }
            }
        }

        if (!result.IsError)
        {
            await _pending.DeleteAsync(request.OrganizationId, replacedFiles);
        }

        return result;
    }

    /// <summary>The output workbook of the run that <paramref name="workbookId"/> names, as the report's reader sees it; null when there is none.</summary>
    public static async Task<RunDocument?> WorkbookAsync(
        RunDocumentStager documents,
        string organizationId,
        string executionId,
        string workbookId,
        CancellationToken cancellationToken)
    {
        List<RunDocument> found = await documents.ReportDocumentsAsync(organizationId, executionId, static _ => false, cancellationToken) ?? [];
        return WorkbookIn(found, workbookId);
    }

    /// <summary>The output workbook among <paramref name="documents"/> that <paramref name="workbookId"/> names; null when there is none.</summary>
    public static RunDocument? WorkbookIn(List<RunDocument> documents, string workbookId)
    {
        return documents.Find(document => document.Id == workbookId && document.IsOutput && WorkbookContentTypes.Contains(document.MediaType));
    }

    private static Error? CheckInput(ProposeWorkbookEditCommand request)
    {
        if (!ReportAgentTools.IsWorkbookId(request.WorkbookId))
        {
            return ReportProposalErrors.InputInvalid("workbookId", "is not a document id from the documents list");
        }

        if (!ReportAgentTools.IsSha256(request.BaseSha256))
        {
            return ReportProposalErrors.InputInvalid("baseSha256", "is not 64 lowercase hex characters");
        }

        if (ReportAgentTools.OutPathOf(request.OutPath) is null)
        {
            return ReportProposalErrors.InputInvalid("outPath", "is not the path of a file under out/, such as out/spread.xlsx");
        }

        if (request.Cells is not { Count: > 0 } || request.Cells.Count > ReportAgentTools.MAX_CELLS)
        {
            return ReportProposalErrors.InputInvalid("cells", $"needs 1 to {ReportAgentTools.MAX_CELLS} cells");
        }

        if (NotACell("cells", request.Cells) is Error notACell)
        {
            return notACell;
        }

        IReadOnlyList<string> withdrawn = request.WithdrawnCells ?? [];
        if (withdrawn.Count > ReportAgentTools.MAX_CELLS)
        {
            return ReportProposalErrors.InputInvalid(WITHDRAWN_CELLS, $"has more than {ReportAgentTools.MAX_CELLS} items");
        }

        if (NotACell(WITHDRAWN_CELLS, withdrawn) is Error notAWithdrawnCell)
        {
            return notAWithdrawnCell;
        }

        if (ReportWorkbookProposal.CellKeys(withdrawn).Overlaps(ReportWorkbookProposal.CellKeys(request.Cells)))
        {
            return ReportProposalErrors.InputInvalid(WITHDRAWN_CELLS, "names a cell that cells lists too. A cell is either changed or withdrawn");
        }

        if (string.IsNullOrWhiteSpace(request.Explanation))
        {
            return ReportProposalErrors.ExplanationMissing;
        }

        if (request.Explanation.Length > ReportAgentTools.EXPLANATION_MAX_LENGTH)
        {
            return ReportProposalErrors.ExplanationTooLong;
        }

        IReadOnlyList<string> paragraphs = request.ParagraphIds ?? [];
        if (paragraphs.Count > ReportAgentTools.MAX_QUOTING_PARAGRAPHS)
        {
            return ReportProposalErrors.InputInvalid("paragraphIds", $"has more than {ReportAgentTools.MAX_QUOTING_PARAGRAPHS} items");
        }

        int bad = paragraphs.ToList().FindIndex(static id => !ReportAgentTools.IsParagraphId(id));
        return bad >= 0
            ? ReportProposalErrors.InputInvalid(string.Format(CultureInfo.InvariantCulture, "paragraphIds item {0}", bad + 1), "is not a paragraph id from report.json")
            : null;
    }

    private static Error? NotACell(string field, IReadOnlyList<string> cells)
    {
        int bad = cells.ToList().FindIndex(static cell => !ReportAgentTools.IsCell(cell));
        return bad >= 0
            ? ReportProposalErrors.InputInvalid(string.Format(CultureInfo.InvariantCulture, "{0} item {1}", field, bad + 1), "is not a cell with its sheet, such as Inputs!B7")
            : null;
    }

    /// <summary>Records the proposal, and names in <paramref name="replacedFiles"/> the pending file a replaced proposal held, which the caller deletes once, after the save.</summary>
    private async Task<ErrorOr<ProposeWorkbookEditResult>> ProposeAsync(ProposeWorkbookEditCommand request, List<string> replacedFiles, CancellationToken cancellationToken)
    {
        AgentConversationTurn? turn = await ReportProposalDrafts.TurnAsync(
            _userData, request.OrganizationId, request.ExecutionId, request.TurnId, cancellationToken);
        if (turn is null || !ReportProposalDrafts.MayPropose(turn))
        {
            return ReportProposalErrors.TurnClosed;
        }

        RunDocument? workbook = await WorkbookAsync(_documents, request.OrganizationId, request.ExecutionId, request.WorkbookId, cancellationToken);
        if (workbook is null)
        {
            return ReportProposalErrors.WorkbookNotFound(request.WorkbookId);
        }

        string? stored = await _documents.Sha256Async(workbook, cancellationToken);
        if (stored is null)
        {
            return ReportProposalErrors.WorkbookUnreadable;
        }

        if (!string.Equals(stored, request.BaseSha256, StringComparison.Ordinal))
        {
            return ReportProposalErrors.WorkbookBaseChanged;
        }

        if (await MissingParagraphAsync(request, cancellationToken) is string missing)
        {
            return ReportProposalErrors.QuotingParagraphNotFound(missing);
        }

        return await ReportProposalDrafts.SaveWhileOpenAsync(_userData, turn.Id, token => RecordAsync(request, turn, workbook, replacedFiles, token), cancellationToken);
    }

    /// <summary>Records the proposal in the open draft, in place of an earlier one of the same workbook.</summary>
    private async Task<ErrorOr<ProposeWorkbookEditResult>> RecordAsync(ProposeWorkbookEditCommand request, AgentConversationTurn turn, RunDocument workbook, List<string> replacedFiles, CancellationToken cancellationToken)
    {
        replacedFiles.Clear();
        ErrorOr<ReportProposalSet> found = await ReportProposalDrafts.OpenSetAsync(
            _userData, request.OrganizationId, request.ExecutionId, turn, cancellationToken);
        if (found.IsError)
        {
            return found.Errors;
        }

        ReportProposalSet set = found.Value;
        string arguments = ArgumentsSha256(request);
        ReportProposalItem? earlier = set.Items.FirstOrDefault(existing =>
            existing.Kind == ReportProposalItemKind.Workbook && existing.TargetId == request.WorkbookId);
        bool repeated = earlier?.ArgumentsSha256 == arguments;
        if (!repeated && request.RefuseNew is Error refused)
        {
            return refused;
        }

        ReportWorkbookProposal? before = earlier is null ? null : ReportWorkbookProposal.FromJson(earlier.NewContent);
        bool sameMessage = string.Equals(earlier?.TurnId ?? set.TurnId, turn.Id, StringComparison.Ordinal);
        IReadOnlyList<string> earlierCells = (sameMessage ? before?.EarlierCells : before?.ChangedCells) ?? [];
        if (!repeated)
        {
            HashSet<string> inDraft = ReportWorkbookProposal.CellKeys([.. before?.Cells ?? [], .. before?.EarlierCells ?? [], .. before?.Withdrawn?.Cells ?? []]);
            List<string> notInDraft = [.. (request.WithdrawnCells ?? []).Where(cell => !inDraft.Contains(ReportWorkbookProposal.CellKey(cell)))];
            if (notInDraft.Count > 0)
            {
                return ReportProposalErrors.CellsNotInDraft(workbook.Name, notInDraft);
            }

            HashSet<string> withdrawn = ReportWorkbookProposal.CellKeys(request.WithdrawnCells ?? []);
            earlierCells = [.. earlierCells.Where(cell => !withdrawn.Contains(ReportWorkbookProposal.CellKey(cell)))];
            HashSet<string> listed = ReportWorkbookProposal.CellKeys(request.Cells);
            List<string> leftOut = [.. earlierCells.Where(cell => !listed.Contains(ReportWorkbookProposal.CellKey(cell)))];
            if (leftOut.Count > 0)
            {
                return ReportProposalErrors.CellsLeftOut(workbook.Name, leftOut);
            }
        }

        ReportProposalItem item = earlier ?? ReportProposalDrafts.NewItem(_userData, set, ReportProposalItemKind.Workbook, request.WorkbookId);
        ReportEarlierWorkbook? kept = KeptUntilChecked(before, earlier, set, turn.Id);
        if (!repeated)
        {
            var proposal = new ReportWorkbookProposal(
                workbook.Name,
                ReportAgentTools.OutPathOf(request.OutPath)!,
                request.Cells,
                request.ParagraphIds ?? [])
            {
                EarlierCells = earlierCells,
                Earlier = kept,
                Withdrawn = before is null ? null : ReportWithdrawnQuotes.Of(before, request, set, turn.Id),
                LastRead = before?.LastReadCells() ?? [],
            };
            string content = proposal.ToJson();
            List<string> dropped = earlier is null ? [] : ReportPendingWorkbooks.DocumentIdsDropped(earlier.NewContent, content);
            item.BaseSha256 = request.BaseSha256;
            item.OldContent = null;
            item.NewContent = content;
            item.Explanation = request.Explanation.Trim();
            item.SourcesJson = null;
            item.ArgumentsSha256 = arguments;
            item.TurnId = turn.Id;
            set.Version = ReportProposalSet.NewVersion();
            set.UpdatedAt = DateTime.UtcNow;
            _ = await _userData.CompleteAsync(cancellationToken);
            replacedFiles.AddRange(dropped);
        }
        else if (!string.Equals(item.TurnId, turn.Id, StringComparison.Ordinal))
        {
            item.TurnId = turn.Id;
            item.NewContent = before is null ? item.NewContent : (before with { EarlierCells = earlierCells, Earlier = kept }).ToJson();
            set.UpdatedAt = DateTime.UtcNow;
            _ = await _userData.CompleteAsync(cancellationToken);
        }

        string setId = set.Id;
        string itemId = item.Id;
        string summary = ReportProposalSetViews.Summary(set.Items);
        return new ProposeWorkbookEditResult(
            setId, itemId, string.Format(CultureInfo.InvariantCulture, RECORDED, summary, request.OutPath), arguments, repeated);
    }

    /// <summary>
    /// The item a call replaces, to keep until the new file passes: the item itself when its file
    /// passed, otherwise what it already kept. An earlier round of the same message counts too, since
    /// the draft goes back to that round when a later one fails.
    /// </summary>
    private static ReportEarlierWorkbook? KeptUntilChecked(ReportWorkbookProposal? before, ReportProposalItem? item, ReportProposalSet set, string turnId)
    {
        return before is { Check: { Passed: true, File: not null } } && item is not null
            ? new ReportEarlierWorkbook(before with { Earlier = null }, item.Explanation, item.ArgumentsSha256, item.TurnId ?? set.TurnId, set.FigureNotice, turnId)
            : before?.Earlier;
    }

    /// <summary>The first quoting paragraph that is not a paragraph of kind Paragraph of this report; null when every one is.</summary>
    private async Task<string?> MissingParagraphAsync(ProposeWorkbookEditCommand request, CancellationToken cancellationToken)
    {
        List<string> named = [.. (request.ParagraphIds ?? []).Distinct(StringComparer.Ordinal)];
        if (named.Count == 0)
        {
            return null;
        }

        HashSet<string> present = [.. await _userData.Repository<ReportParagraph>()
            .GetAll()
            .AsNoTracking()
            .Where(paragraph => named.Contains(paragraph.Id)
                && paragraph.Kind == ReportParagraphKind.Paragraph
                && paragraph.Section.WorkflowReport.WorkflowExecutionId == request.ExecutionId
                && paragraph.Section.WorkflowReport.OrganizationId == request.OrganizationId)
            .Select(static paragraph => paragraph.Id)
            .ToListAsync(cancellationToken)];
        return named.Find(id => !present.Contains(id));
    }

    private static string ArgumentsSha256(ProposeWorkbookEditCommand request)
    {
        return JsonSerializer.Serialize(
            new { request.WorkbookId, request.BaseSha256, request.OutPath, request.Cells, request.Explanation, ParagraphIds = request.ParagraphIds ?? [], WithdrawnCells = request.WithdrawnCells ?? [] },
            _json).GetSha256HashLowercase();
    }
}
