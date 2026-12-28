using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Text;
using IniaAi.Common.Enums;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Core.Workflows.Annotations;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.FileFormats.Excel.CellCheck;
using IniaAi.FileFormats.Inspection;
using IniaAi.FileFormats.Inspection.Checks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The workbook part of the check at the end of each round of a report turn. For each workbook item
/// the turn proposed, it reads exactly the file the proposal named from the round's out/ files,
/// caps its size, reads its type from its bytes and never from its name, confirms the original is
/// still the run's output at the proposal's base, and runs the cell check
/// (<see cref="WorkbookCellCheck"/>). A file that passes is stored as a pending file
/// (<see cref="ReportPendingWorkbooks"/>) and replaces any earlier one of the item; a file that
/// fails leaves the item with no pending file of its own, while the one an earlier message left
/// stays kept with it. A paragraph of the draft that may still quote a withdrawn change of a
/// checked workbook is a finding, and while one stands the workbook has a line for the analyst
/// that Accept must confirm (<see cref="ReportWithdrawnQuotes"/>). Each problem is a numbered finding for Inia's next
/// round, and the cells and moved results of every checked file in the set are text changes for
/// the stale-text check. A file that passes the cell check is recalculated by the runtime
/// (<see cref="IAgentWorkbookRecalculator"/>, read by <see cref="ReportFinalRecalculation"/>), and
/// the lines it puts at the top of the set are returned for Accept to confirm. The text cells of
/// the run's workbooks are searched for figures a change replaced. Logs hold ids and counts only.
/// </summary>
public sealed partial class ReportWorkbookGate
{
    public const string MESSAGE_RESOURCE = "report-agent-workbook-check.md";

    private const string FINDINGS_SLOT = "{findings}";
    private const string LINE = "[W{0}] {1}";
    private const string WARNING = "warning, the file still passes: ";
    private const string NEUTRAL_NAME = "workbook";
    private const string WORKBOOK_PREFIX = "workbook:";
    private const string WORKBOOK_CHANGE = WORKBOOK_PREFIX + "{0}:{1}";
    private const int MAX_TEXT_CELLS = 5000;
    private const int MAX_NUMBER_CELLS = 20000;
    private const int MAX_LISTED_COPIES = 20;
    private const int MAX_COPY_VALUES = 3;
    private const int MIN_COPIED_TEXT_CHARS = 40;
    private const int MAX_FINDINGS_PER_FILE = 10;

    /// <summary>The most lines one round sends about workbooks.</summary>
    internal const int MAX_LINES = 40;

    private const double BYTES_PER_MEGABYTE = 1024 * 1024;

    private static readonly Lazy<string> _message = new(() => ReportAgentConversationConsumer.ReadResource(MESSAGE_RESOURCE));

    private static readonly FileContentInspector _inspector = new(
    [
        new SizeLimitCheck(),
        new ArchiveStructureCheck(),
        new ContentTypeDetectionCheck(),
        new EncryptionCheck(),
    ]);

    private static readonly FileInspectionLimits _limits = FileInspectionLimits.Default with { MaxFileBytes = ReportAgentTools.WORKBOOK_MAX_BYTES };

    private readonly IUserDataUnitOfWork _userData;
    private readonly RunDocumentStager _documents;
    private readonly ReportPendingWorkbooks _pending;
    private readonly IAgentWorkbookRecalculator _recalculator;
    private readonly ILogger<ReportWorkbookGate> _logger;

    /// <summary>The run's output workbooks and their text cells, read once per turn.</summary>
    private readonly Dictionary<string, TurnTextCells> _textCells = new(StringComparer.Ordinal);

    public ReportWorkbookGate(
        IUserDataUnitOfWork userData,
        RunDocumentStager documents,
        ReportPendingWorkbooks pending,
        IAgentWorkbookRecalculator recalculator,
        ILogger<ReportWorkbookGate> logger)
    {
        _userData = userData;
        _documents = documents;
        _pending = pending;
        _recalculator = recalculator;
        _logger = logger;
    }

    /// <summary>
    /// Checks the files of the workbook items <paramref name="turn"/> proposed in <paramref name="set"/>,
    /// records each check, and returns the findings and the workbook text changes of the set. A
    /// storage or database failure while one item is checked never fails the turn: the item keeps
    /// the check it had, and Inia is told the file could not be checked. Only a stop, through
    /// <paramref name="cancellationToken"/>, ends the review early.
    /// </summary>
    public async Task<WorkbookRoundReview> ReviewAsync(
        AgentConversationTurn turn,
        string organizationId,
        string executionId,
        ReportProposalSet set,
        AgentConversationRound round,
        CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var warnings = new List<string>();
        var all = new List<TextChange>();
        var own = new List<TextChange>();
        var headline = new List<string>();
        var checkedFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        var documents = new RoundDocuments(_documents, organizationId, executionId);
        List<ReportProposalItem> workbooks = [.. set.Items.Where(static item => item.Kind == ReportProposalItemKind.Workbook)];
        List<ReportProposalItem> paragraphs = [.. set.Items.Where(static item => item.Kind == ReportProposalItemKind.Paragraph)];
        HashSet<string> proposed = [.. paragraphs.Select(static item => item.TargetId)];
        foreach (ReportProposalItem item in workbooks)
        {
            ReportWorkbookProposal? stored = ReportWorkbookProposal.FromJson(item.NewContent);
            if (stored is null)
            {
                continue;
            }

            ReportWorkbookProposal proposal = stored;
            ReportWorkbookCheck? check = proposal.Check;
            bool ours = string.Equals(item.TurnId ?? set.TurnId, turn.Id, StringComparison.Ordinal);
            bool checkedNow = false;
            if (ours)
            {
                try
                {
                    Reviewed reviewed = await CheckAsync(organizationId, documents, item, proposal, round, turn.UserMessage, cancellationToken);
                    check = reviewed.Check;
                    proposal = reviewed.Proposal;
                    checkedNow = true;
                    if (reviewed.Content is { } content)
                    {
                        checkedFiles[item.TargetId] = content;
                    }

                    findings.AddRange(reviewed.Findings);
                    warnings.AddRange(reviewed.Warnings);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(exception, "Report turn {TurnId} round {Round}: workbook item {ItemId} could not be checked; it keeps its earlier check", turn.Id, round.Round, item.Id);
                    findings.Add($"{ReportAgentTools.OUT_FOLDER}{proposal.OutPath} could not be checked just now. Keep the file there and answer again. If it is still not checked, tell the analyst the workbook change could not be checked.");
                }

                if (checkedNow && check is { Passed: true })
                {
                    findings.AddRange(proposal.ParagraphIds
                        .Where(id => !proposed.Contains(id))
                        .Select(id => string.Format(
                            CultureInfo.InvariantCulture,
                            "You named paragraph {0} as quoting {1}, but the draft has no new text for it. Propose its new text, or propose the workbook again without it.",
                            id,
                            proposal.WorkbookName)));
                }
            }

            if (check is { Passed: true })
            {
                List<WithdrawnQuote> quotes = ReportWithdrawnQuotes.Find(proposal, check, paragraphs);
                if (proposal.Withdrawn?.TurnId == turn.Id)
                {
                    findings.AddRange(quotes.Select(quote => ReportWithdrawnQuotes.ForInia(quote, proposal)));
                }

                try
                {
                    proposal = await WithWithdrawnLineAsync(item, proposal, quotes, organizationId, executionId, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(exception, "Report turn {TurnId} round {Round}: the withdrawal line of workbook item {ItemId} could not be stored; the set's warning still has one", turn.Id, round.Round, item.Id);
                    if (quotes.Count > 0)
                    {
                        proposal = proposal with { Withdrawn = proposal.Withdrawn! with { Headline = ReportWithdrawnQuotes.ForAnalyst(proposal, [string.Empty]) } };
                    }
                }

                headline.AddRange(proposal.Headline());
                List<TextChange> changes = Changes(item, check);
                all.AddRange(changes);
                if (ours)
                {
                    own.AddRange(changes);
                }
            }
        }

        if (workbooks.Count > 0)
        {
            _logger.LogInformation(
                "Report turn {TurnId} round {Round}: {Workbooks} workbook proposal(s) in set {SetId}, {Findings} finding(s), {Warnings} warning(s)",
                turn.Id, round.Round, workbooks.Count, set.Id, findings.Count, warnings.Count);
        }

        return new WorkbookRoundReview(findings, all, own) { Warnings = warnings, Headline = headline, CheckedFiles = checkedFiles };
    }

    /// <summary>The proposal with the analyst's line about <paramref name="quotes"/>, or with none when there are none, stored with the item when the line changed.</summary>
    private async Task<ReportWorkbookProposal> WithWithdrawnLineAsync(
        ReportProposalItem item,
        ReportWorkbookProposal proposal,
        List<WithdrawnQuote> quotes,
        string organizationId,
        string executionId,
        CancellationToken cancellationToken)
    {
        if (proposal.Withdrawn is not { } withdrawn)
        {
            return proposal;
        }

        string? line = null;
        if (quotes.Count > 0)
        {
            Dictionary<string, ProposalPlace> places = await ReportProposalSetViews.PlacesAsync(
                _userData, organizationId, executionId, quotes.Select(static quote => quote.ParagraphId), cancellationToken);
            line = ReportWithdrawnQuotes.ForAnalyst(proposal, [.. quotes
                .Select(quote => places.GetValueOrDefault(quote.ParagraphId) ?? ProposalPlace.Gone)
                .OrderBy(static place => place.SectionOrder)
                .ThenBy(static place => place.Order)
                .Select(static place => StaleFigures.Place(place.Section, place.Subheading))]);
        }

        if (string.Equals(line, withdrawn.Headline, StringComparison.Ordinal))
        {
            return proposal;
        }

        ReportWorkbookProposal lined = proposal with { Withdrawn = withdrawn with { Headline = line } };
        string itemId = item.Id;
        string? arguments = item.ArgumentsSha256;
        string content = lined.ToJson();
        _ = await _userData.Repository<ReportProposalItem>()
            .GetAll()
            .Where(row => row.Id == itemId && row.ArgumentsSha256 == arguments && row.Set!.State == ReportProposalSetState.Open)
            .ExecuteUpdateAsync(row => row.SetProperty(update => update.NewContent, content), cancellationToken);
        return lined;
    }

    /// <summary>
    /// The text cells of the run's output workbooks that still state a figure one of
    /// <paramref name="changes"/> replaced, or hold the whole old text of a changed paragraph, and the
    /// typed numbers that are copies of a figure a change of another workbook replaced, each
    /// with its file and cell. A cell the draft already changes is left out. A workbook a file of this round changes is read as that file; every
    /// other workbook is read once per turn. Read only when a change replaced a figure or a paragraph.
    /// A workbook that cannot be read is named, never left out in silence. <paramref name="draft"/> is every change of the draft.
    /// </summary>
    public async Task<StaleWorkbookCells> StaleCellsAsync(
        string turnId,
        string organizationId,
        string executionId,
        IReadOnlyList<TextChange> changes,
        IReadOnlyList<TextChange> draft,
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> checkedFiles,
        ReportProposalSet set,
        CancellationToken cancellationToken)
    {
        List<string> oldTexts = [.. changes
            .Where(static change => !change.IsCellValue && !change.ParagraphId.StartsWith(WORKBOOK_PREFIX, StringComparison.Ordinal))
            .Select(static change => Normalized(StaleFigures.Text(change.OldContent)))
            .Where(static text => text.Length >= MIN_COPIED_TEXT_CHARS)
            .Distinct(StringComparer.Ordinal)];
        if (!StaleFigures.ReplaceAFigure(changes) && oldTexts.Count == 0)
        {
            return StaleWorkbookCells.None;
        }

        List<StaleWorkbookCell> found = [];
        List<string> unread = [];
        bool wereListed = true;
        try
        {
            await FindStaleCellsAsync(turnId, organizationId, executionId, changes, draft, oldTexts, checkedFiles, DraftCells(set), found, unread, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "Report turn {TurnId}: the output workbooks of run {ExecutionId} could not be listed for stale cells; the analyst is told", turnId, LogSanitizer.ForLog(executionId));
            wereListed = false;
        }

        if (found.Count > 0)
        {
            _logger.LogInformation("Run {ExecutionId}: {Cells} workbook cell(s) still state what the draft replaces", LogSanitizer.ForLog(executionId), found.DistinctBy(static cell => (cell.Workbook, cell.Cell)).Count());
        }

        return new StaleWorkbookCells(found, unread, wereListed);
    }

    private async Task FindStaleCellsAsync(
        string turnId,
        string organizationId,
        string executionId,
        IReadOnlyList<TextChange> changes,
        IReadOnlyList<TextChange> draft,
        List<string> oldTexts,
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> checkedFiles,
        Dictionary<string, HashSet<string>> draftCells,
        List<StaleWorkbookCell> found,
        List<string> unread,
        CancellationToken cancellationToken)
    {
        if (!_textCells.TryGetValue(turnId, out TurnTextCells? turn))
        {
            turn = new TurnTextCells(
                [.. (await _documents.ReportDocumentsAsync(organizationId, executionId, static _ => false, cancellationToken) ?? [])
                    .Where(static document => document.IsOutput && ProposeWorkbookEditCommandHandler.WorkbookContentTypes.Contains(document.MediaType))]);
            _textCells[turnId] = turn;
        }

        foreach (RunDocument workbook in turn.Workbooks)
        {
            bool readNow = checkedFiles.TryGetValue(workbook.Id, out ReadOnlyMemory<byte> checkedFile);
            SearchedCells? searched = null;
            try
            {
                searched = readNow
                    ? CellsOf(workbook, checkedFile, executionId)
                    : await StoredCellsAsync(turn, workbook, executionId, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(exception, "Report turn {TurnId}: workbook {DocumentId} of run {ExecutionId} could not be read for stale cells; the analyst is told", turnId, workbook.Id, LogSanitizer.ForLog(executionId));
            }

            if (searched is null)
            {
                unread.Add(workbook.Name);
                continue;
            }

            // A file an earlier message changed is not among this round's, so its changed cells are not read as they were.
            HashSet<string> changedCells = readNow ? [] : draftCells.GetValueOrDefault(workbook.Id) ?? [];
            List<WorkbookTextCell> cells = [.. searched.Texts.Where(cell => !changedCells.Contains(ReportWorkbookProposal.CellKey(cell.Cell)))];
            found.AddRange(Copies(workbook, searched, changedCells, changes));

            Dictionary<string, string?> before = draft
                .Where(change => change.IsCellValue && change.WorkbookId == workbook.Id)
                .GroupBy(static change => ReportWorkbookProposal.CellKey(change.Cell!), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static cell => cell.Key, static cell => cell.First().OldContent, StringComparer.OrdinalIgnoreCase);
            List<ReportTextPlace> places = [.. cells.Select(cell => new ReportTextPlace(cell.Cell, cell.Cell, IsTable: false, [cell.Text]) { OldText = before.GetValueOrDefault(ReportWorkbookProposal.CellKey(cell.Cell)) })];
            HashSet<string> named = [];
            foreach (StaleFigure stale in StaleFigures.Find(places, changes, draft))
            {
                _ = named.Add(stale.ParagraphId);
                found.Add(new StaleWorkbookCell(workbook.Name, stale.ParagraphId, stale.Figure) { WorkbookId = workbook.Id, WrittenAs = stale.WrittenAs });
            }

            found.AddRange(cells
                .Where(cell => !named.Contains(cell.Cell) && oldTexts.Exists(old => Normalized(cell.Text).Contains(old, StringComparison.Ordinal)))
                .Select(cell => new StaleWorkbookCell(workbook.Name, cell.Cell, null) { WorkbookId = workbook.Id }));
        }
    }

    /// <summary>
    /// The typed numbers of <paramref name="workbook"/> that are copies of a figure a change of another
    /// workbook replaced, as stored or as its cell showed it. Only a distinctive number counts
    /// (<see cref="ReplacedFigures.DistinctiveDigits"/>), so an equal rate or count is not taken for a copy.
    /// </summary>
    private static IEnumerable<StaleWorkbookCell> Copies(RunDocument workbook, SearchedCells searched, HashSet<string> changedCells, IReadOnlyList<TextChange> changes)
    {
        Dictionary<string, TextChange> shown = changes
            .Where(static change => change.IsCellShown)
            .GroupBy(static change => change.ParagraphId, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.Ordinal);
        ILookup<string, TextChange> replaced = changes
            .Where(change => change.WorkbookId is not null && change.WorkbookId != workbook.Id)
            .Select(static change => (Digits: ReplacedFigures.DistinctiveDigits(change.OldContent), Change: change))
            .Where(static entry => entry.Digits is not null && entry.Digits != ReplacedFigures.DistinctiveDigits(entry.Change.NewContent))
            .ToLookup(static entry => entry.Digits!, entry => shown.GetValueOrDefault(entry.Change.ParagraphId, entry.Change), StringComparer.Ordinal);
        if (replaced.Count == 0)
        {
            yield break;
        }

        foreach (WorkbookNumberCell cell in searched.Numbers.Where(cell => !changedCells.Contains(ReportWorkbookProposal.CellKey(cell.Cell))))
        {
            List<TextChange> originals = [.. replaced[ReplacedFigures.DistinctiveDigits(cell.Value) ?? string.Empty]];
            if (originals.Count > 0)
            {
                yield return new StaleWorkbookCell(workbook.Name, cell.Cell, originals[0].OldContent)
                {
                    WorkbookId = workbook.Id,
                    IsCopy = true,
                    NewFigure = NewFigure(originals, searched.NumberLabels.GetValueOrDefault(cell.Cell)),
                };
            }
        }
    }

    /// <summary>
    /// What the figure a cell copies is now. Two results can have been equal and move apart, so when the new
    /// values differ, the one whose row has exactly the copy's own label (<paramref name="label"/>) counts, case, spaces and
    /// punctuation aside: "Net income before tax" is not "Net income". Otherwise each value with its row's label, and null when they cannot be told apart.
    /// </summary>
    private static string? NewFigure(List<TextChange> originals, string? label)
    {
        List<TextChange> values = [.. originals.DistinctBy(static change => (change.NewContent, change.Label))];
        List<TextChange>[] choices =
        [
            values,
            string.IsNullOrWhiteSpace(label) ? [] : values.FindAll(change => string.Equals(BareLabel(change.Label), BareLabel(label), StringComparison.OrdinalIgnoreCase)),
        ];
        if (Array.Find(choices, static choice => choice.DistinctBy(static change => change.NewContent, StringComparer.Ordinal).Count() == 1) is { } chosen)
        {
            return chosen[0].NewContent;
        }

        return values.Count > MAX_COPY_VALUES || values.Exists(static change => string.IsNullOrWhiteSpace(change.Label))
            ? null
            : string.Join(" or ", values.Select(static change => $"{change.NewContent} for {change.Label}"));
    }

    private static string? BareLabel(string? label)
    {
        return label is null ? null : LabelPunctuationRegex().Replace(label, string.Empty);
    }

    /// <summary>The cells the draft's checked workbook changes change, by the workbook.</summary>
    private static Dictionary<string, HashSet<string>> DraftCells(ReportProposalSet set)
    {
        return set.Items
            .Where(static item => item.Kind == ReportProposalItemKind.Workbook)
            .Select(static item => (item.TargetId, ReportWorkbookProposal.FromJson(item.NewContent)?.Check))
            .Where(static entry => entry.Check is { Passed: true })
            .ToDictionary(static entry => entry.TargetId, static entry => ReportWorkbookProposal.CellKeys(entry.Check!.Cells.Select(static cell => cell.Cell)), StringComparer.Ordinal);
    }

    /// <summary>Drops what the turn's rounds kept, once the turn ends.</summary>
    public void Forget(string turnId)
    {
        _ = _textCells.Remove(turnId);
    }

    /// <summary>
    /// The stale cells as findings for Inia: one for each text cell and figure, and one for the typed
    /// copies of a workbook, each with the cells it names. Copies past the first ones are only counted.
    /// </summary>
    public static IEnumerable<StaleCellLine> Lines(IReadOnlyList<StaleWorkbookCell> cells)
    {
        return cells.Where(static cell => !cell.IsCopy).Select(static cell => new StaleCellLine(ForInia(cell), [cell]))
            .Concat(cells.Where(static cell => cell.IsCopy)
                .GroupBy(static cell => (cell.WorkbookId, cell.Workbook))
                .Select(static workbook => new StaleCellLine(CopiesForInia(workbook.Key.Workbook, [.. workbook]), [.. workbook.Take(MAX_LISTED_COPIES)])));
    }

    private static string CopiesForInia(string workbook, List<StaleWorkbookCell> copies)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} holds typed copies of figures that a change of another workbook in the draft replaces: {1}{2}. Change them in your copy of that workbook with xlsx-edit and propose it in the same draft. Leave a number that means something else there. When you leave a copy, say in your answer that this workbook still holds the old figures.",
            workbook,
            string.Join(", ", copies.Take(MAX_LISTED_COPIES).Select(static copy => $"{copy.Cell} ({copy.Figure}{(copy.NewFigure is null ? string.Empty : ", now " + copy.NewFigure)})")),
            copies.Count > MAX_LISTED_COPIES ? string.Format(CultureInfo.InvariantCulture, " and {0} more", copies.Count - MAX_LISTED_COPIES) : string.Empty);
    }

    /// <summary>A stale text cell as a finding for Inia, naming the file, the sheet and the cell.</summary>
    public static string ForInia(StaleWorkbookCell cell)
    {
        return cell.Figure is { } figure
            ? $"{cell.Workbook}, cell {cell.Cell}, still states {figure}, which a change in the draft replaces. Change the cell with xlsx-edit in your copy of the workbook and propose the workbook again, or leave it if the figure means something else there."
            : $"{cell.Workbook}, cell {cell.Cell}, still holds the old text of a paragraph the draft changes. Change the cell with xlsx-edit in your copy of the workbook and propose the workbook again.";
    }

    private async Task<SearchedCells?> StoredCellsAsync(TurnTextCells turn, RunDocument workbook, string executionId, CancellationToken cancellationToken)
    {
        if (turn.Cells.TryGetValue(workbook.Id, out SearchedCells? cached))
        {
            return cached;
        }

        byte[]? bytes = await _documents.ReadOriginalAsync(workbook, cancellationToken);
        SearchedCells? cells = bytes is null ? null : CellsOf(workbook, bytes, executionId);
        turn.Cells[workbook.Id] = cells;
        return cells;
    }

    private SearchedCells? CellsOf(RunDocument workbook, ReadOnlyMemory<byte> bytes, string executionId)
    {
        if (WorkbookFacts.Read(bytes) is not { } facts)
        {
            return null;
        }

        IReadOnlyList<WorkbookTextCell> cells = facts.TextCells(MAX_TEXT_CELLS);
        if (cells.Count >= MAX_TEXT_CELLS)
        {
            _logger.LogInformation("Run {ExecutionId}: workbook {DocumentId} has more than {Max} text cells; the first {Max} were searched", LogSanitizer.ForLog(executionId), workbook.Id, MAX_TEXT_CELLS, MAX_TEXT_CELLS);
        }

        IReadOnlyList<WorkbookNumberCell> numbers = facts.TypedNumbers(static value => ReplacedFigures.DistinctiveDigits(value) is not null, MAX_NUMBER_CELLS);
        return new SearchedCells(cells, numbers, facts.RowLabels(numbers.Select(static number => number.Cell)));
    }

    private static string Normalized(string text)
    {
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>What Inia reads in its next round: the findings as numbered lines, then what to do. A name, a value or a formula from the workbook stays on its line, whatever it holds.</summary>
    public static string Message(IReadOnlyList<string> findings)
    {
        var lines = new StringBuilder();
        foreach ((string finding, int index) in findings.Take(MAX_LINES).Select(static (finding, index) => (finding, index)))
        {
            _ = lines.AppendLine(string.Format(CultureInfo.InvariantCulture, LINE, index + 1, ReportPromptText.OneLine(finding)));
        }

        return _message.Value.Replace(FINDINGS_SLOT, lines.ToString().TrimEnd(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Checks the named file of one item, stores it when it passes, and records the check with the
    /// item. A file missing from a later round keeps the pass an earlier round recorded, since the
    /// proposal has not changed since. Stored bytes whose rows were not saved, because the item
    /// changed, the set closed, the save failed or the turn was stopped, are deleted at once.
    /// </summary>
    private async Task<Reviewed> CheckAsync(
        string organizationId,
        RoundDocuments documents,
        ReportProposalItem item,
        ReportWorkbookProposal proposal,
        AgentConversationRound round,
        string request,
        CancellationToken cancellationToken)
    {
        string named = ReportAgentTools.OUT_FOLDER + proposal.OutPath;
        ReportWorkbookCheck? earlierCheck = proposal.Check;
        List<string> before = [.. proposal.PendingDocumentIds()];
        Checked result = await CheckFileAsync(organizationId, documents, item, proposal, named, round, request, cancellationToken);
        if (result.Missing && earlierCheck is { Passed: true })
        {
            return new Reviewed(proposal, earlierCheck, [], []);
        }

        var check = new ReportWorkbookCheck(round.Round, result.Passed, [.. result.Findings, .. result.Warnings], result.Recalculated)
        {
            Cells = result.Cells,
            MovedResults = [.. result.MovedResults.Take(ReportWorkbookCheck.MAX_MOVED_RESULTS)],
            MovedResultCount = result.MovedResultCount ?? result.MovedResults.Count,
            Shown = [.. result.Shown.Take(ReportWorkbookCheck.MAX_SHOWN)],
            KeptCells = result.KeptCells,
            UnconfirmedNotice = result.UnconfirmedNotice,
            Headline = result.Headline,
            UnavailableReason = result.UnavailableReason,
            RowLabels = result.Reading.RowLabels,
            ColumnHeadings = result.Reading.ColumnHeadings,
            StoredShown = result.Reading.StoredShown,
            KeyResults = result.Reading.KeyResults,
            Beside = result.Reading.Beside,
        };

        PendingUpload? upload = null;
        if (result.Passed)
        {
            ReportPendingWorkbook? same = new[] { earlierCheck?.File, proposal.Earlier?.Proposal.Check?.File }
                .FirstOrDefault(file => file is not null && string.Equals(file.Sha256, result.Sha256, StringComparison.Ordinal));
            if (same is not null)
            {
                check = check with { File = same };
            }
            else
            {
                upload = await _pending.UploadAsync(organizationId, result.Original!, result.File, result.Sha256!, result.MediaType!.Value, cancellationToken);
                check = check with { File = upload.Pending };
            }
        }

        ReportWorkbookProposal reviewed = proposal with
        {
            Check = check,
            Earlier = check.Passed ? null : proposal.Earlier,
            LastRead = check.Passed ? [] : (proposal with { Check = check }).LastReadCells(),
        };
        List<string> dropped = [.. before.Except(reviewed.PendingDocumentIds(), StringComparer.Ordinal)];
        bool recorded;
        try
        {
            recorded = await RecordAsync(item, reviewed, proposal.Check, upload, cancellationToken);
        }
        catch
        {
            await SettleAfterFailedRecordAsync(organizationId, item.SetId, upload, dropped);
            throw;
        }

        if (!recorded)
        {
            if (upload is not null)
            {
                await _pending.ReleaseAsync(upload);
            }

            return new Reviewed(proposal, null, [], []);
        }

        await _pending.DeleteAsync(organizationId, dropped);
        return new Reviewed(reviewed, check, result.Findings, result.Warnings) { Content = result.Passed ? result.File : null };
    }

    /// <summary>
    /// After a record that threw, such as one stopped while its commit ran, reads whether the rows of
    /// <paramref name="upload"/> were saved, since the exception does not say. Bytes whose rows were
    /// not saved are released; when the rows were saved, the item holds the new file and the files it
    /// dropped are deleted. With no upload, the set's items are read again, and the dropped files are
    /// deleted when none of them names one. When a read fails too, the bytes stay: a file left behind costs
    /// storage, while released bytes under saved rows break the download.
    /// </summary>
    private async Task SettleAfterFailedRecordAsync(string organizationId, string setId, PendingUpload? upload, List<string> dropped)
    {
        if (upload is null)
        {
            if (dropped.Count > 0 && await NamedAsync(setId, dropped) is false)
            {
                await _pending.DeleteAsync(organizationId, dropped);
            }

            return;
        }

        bool? saved = await _pending.SavedAsync(upload);
        if (saved is false)
        {
            await _pending.ReleaseAsync(upload);
        }
        else if (saved is true)
        {
            await _pending.DeleteAsync(organizationId, dropped);
        }
    }

    /// <summary>Whether an item of set <paramref name="setId"/>, read again from the database, names one of the pending files <paramref name="documentIds"/>; null when the read fails.</summary>
    private async Task<bool?> NamedAsync(string setId, List<string> documentIds)
    {
        try
        {
            List<string> contents = await _userData.Repository<ReportProposalItem>()
                .GetAll()
                .AsNoTracking()
                .Where(row => row.SetId == setId && row.Kind == ReportProposalItemKind.Workbook)
                .Select(static row => row.NewContent)
                .ToListAsync(CancellationToken.None);
            return ReportPendingWorkbooks.DocumentIdsIn(contents).Exists(documentIds.Contains);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not read whether set {SetId} still names its pending workbook; the file stays", LogSanitizer.ForLog(setId));
            return null;
        }
    }

    private async Task<Checked> CheckFileAsync(
        string organizationId,
        RoundDocuments documents,
        ReportProposalItem item,
        ReportWorkbookProposal proposal,
        string named,
        AgentConversationRound round,
        string request,
        CancellationToken cancellationToken)
    {
        AgentRunRecarriedFile? file = round.OutFiles.FirstOrDefault(outFile => string.Equals(outFile.Path, proposal.OutPath, StringComparison.Ordinal));
        if (file is null)
        {
            return Checked.Failed($"{named} was not among your files when your round ended. Save your copy there with xlsx-edit, and keep it until you answer.") with { Missing = true };
        }

        if (file.Content.Length > ReportAgentTools.WORKBOOK_MAX_BYTES)
        {
            return Checked.Failed(string.Format(
                CultureInfo.InvariantCulture,
                "{0} is {1:0.0} MB, over the {2:0} MB a workbook may be. Tell the analyst the workbook is too large to change.",
                named,
                file.Content.Length / BYTES_PER_MEGABYTE,
                ReportAgentTools.WORKBOOK_MAX_BYTES / BYTES_PER_MEGABYTE));
        }

        FileInspection inspection = _inspector.Inspect(ArrayOf(file.Content), NEUTRAL_NAME, _limits);
        if (inspection.Outcome != FileInspectionOutcome.Accepted
            || inspection.MediaType is not (MediaType.ApplicationVndOpenXmlFormatsOfficeDocumentSpreadsheetMlSheet or MediaType.ApplicationVndMsExcelSheetMacroEnabled12))
        {
            return Checked.Failed($"{named} is not an .xlsx or .xlsm workbook. Copy the staged workbook to out/ again and change it only with xlsx-edit.");
        }

        RunDocument? original = await documents.WorkbookAsync(item.TargetId, cancellationToken);
        byte[]? originalBytes = original is null ? null : await _documents.ReadOriginalAsync(original, cancellationToken);
        if (original is null || originalBytes is null)
        {
            return Checked.Failed($"The workbook {proposal.WorkbookName} is no longer an output of this run, or cannot be read. Tell the analyst it cannot be changed now, and propose nothing more for it.");
        }

        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(originalBytes)), item.BaseSha256, StringComparison.Ordinal))
        {
            return Checked.Failed($"The workbook {proposal.WorkbookName} changed after you proposed your change. Tell the analyst it changed, and propose nothing more for it in this request.");
        }

        WorkbookCellCheckResult cells = WorkbookCellCheck.Run(originalBytes, file.Content, proposal.Cells);
        List<string> findings = [.. cells.Refusals.Take(MAX_FINDINGS_PER_FILE).Select(refusal => $"{named}: {refusal.Message}")];
        List<string> warnings = [.. cells.Warnings.Take(MAX_FINDINGS_PER_FILE).Select(warning => $"{named} ({WARNING}{warning.Message})")];
        WorkbookFacts? facts = WorkbookFacts.Read(originalBytes);
        if (!cells.Passed)
        {
            return new Checked(false, findings, cells.Cells, cells.MovedResults) { Warnings = warnings, Reading = CellReading.Of(facts, null, cells.Cells, cells.MovedResults, [], false) };
        }

        WorkbookFacts? editedFacts = WorkbookFacts.Read(file.Content);
        HashSet<string> changed = ReportWorkbookProposal.CellKeys(cells.Cells.Select(static cell => cell.Cell));
        List<string> lost = [.. proposal.EarlierCells.Where(cell => !changed.Contains(ReportWorkbookProposal.CellKey(cell)))];
        if (lost.Count > 0)
        {
            findings.Add($"{named} does not change {ReportWorkbookProposal.Named(lost)}, which an earlier message of your draft lists as changed. Make that change in the file. When the analyst no longer wants it, propose the workbook again with the cell in withdrawnCells and not in cells.");
            return new Checked(false, findings, cells.Cells, cells.MovedResults) { Warnings = warnings, Reading = CellReading.Of(facts, editedFacts, cells.Cells, cells.MovedResults, [], false) };
        }

        bool macroEnabled = inspection.MediaType == MediaType.ApplicationVndMsExcelSheetMacroEnabled12;
        if (facts is { DroppedOutcomeNames: > 0 })
        {
            _logger.LogWarning("Workbook item {ItemId}: {Names} outcome name(s) left out, each refers to a range, a formula or another workbook", item.Id, facts.DroppedOutcomeNames);
        }

        List<string> outcomes = [.. (facts?.OutcomeCells ?? []).Select(static outcome => outcome.Cell).Distinct(StringComparer.OrdinalIgnoreCase)];
        List<string> measures = [.. (facts?.CreditMeasureCells(Math.Max(0, IAgentWorkbookRecalculator.MAX_WATCHED - outcomes.Count), cancellationToken) ?? []).Except(outcomes, StringComparer.OrdinalIgnoreCase)];
        WorkbookRecalculation reply = await _recalculator.RecalculateAsync(originalBytes, file.Content, macroEnabled, [.. outcomes.Concat(measures).Select(WorkbookFacts.RuntimeName).OfType<string>()], cancellationToken);
        WorkbookRecalculation recalculation = WithoutMeasures(reply, measures);
        FinalReading final = ReportFinalRecalculation.Read(named, proposal.WorkbookName, recalculation, facts, cells, request);
        findings.AddRange(final.Findings);
        warnings.AddRange(final.Warnings);
        _logger.LogInformation(
            "Workbook item {ItemId}: final recalculation {Outcome}, {Moved} moved result(s), {Errors} new error(s), {Kept} kept cell(s), {Unconfirmed} unconfirmed cell(s), {Headline} headline line(s)",
            item.Id,
            recalculation.Recalculated ? "ran" : recalculation.UnavailableReason,
            recalculation.ChangedCount + recalculation.VolatileChangedCount,
            recalculation.NewErrors.Count,
            final.KeptCells.Count,
            recalculation.UnconfirmedCount,
            final.Headline.Count);
        IReadOnlyList<MovedResult> movedResults = recalculation.Recalculated ? final.MovedResults : cells.MovedResults;
        return new Checked(final.Findings.Count == 0, findings, cells.Cells, movedResults)
        {
            Warnings = warnings,
            Reading = CellReading.Of(
                facts,
                editedFacts,
                cells.Cells,
                movedResults,
                facts is null ? [] : ReportFinalRecalculation.KeyResults(reply, facts, cells, [.. outcomes, .. measures]),
                recalculation.Recalculated),
            Original = original,
            File = file.Content,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(file.Content.Span)),
            MediaType = inspection.MediaType,
            Recalculated = recalculation.Recalculated,
            MovedResultCount = final.MovedResultCount,
            Shown = final.Shown,
            KeptCells = final.KeptCells,
            UnconfirmedNotice = final.UnconfirmedNotice,
            Headline = final.Headline,
            UnavailableReason = final.UnavailableReason,
        };
    }

    /// <summary>The recalculation as the checks for Inia read it: the watched credit measures only choose what the analyst sees first, so they raise no finding or warning.</summary>
    private static WorkbookRecalculation WithoutMeasures(WorkbookRecalculation recalculation, IReadOnlyList<string> measures)
    {
        HashSet<string> left = ReportWorkbookProposal.CellKeys(measures);
        return left.Count == 0 ? recalculation : recalculation with { Watched = [.. recalculation.Watched.Where(watched => !left.Contains(ReportWorkbookProposal.CellKey(watched.Cell)))] };
    }

    /// <summary>
    /// Writes the item's checked content <paramref name="reviewed"/>, and saves the rows of a newly stored file, while the set is
    /// open and the item still holds the proposal the check read; then renews the set's version,
    /// since the set the analyst sees changed. A check that differs from the recorded one only in its
    /// round changes nothing, so nothing is written and the version stays. False when the item or
    /// the set changed, in which case nothing is saved.
    /// </summary>
    private async Task<bool> RecordAsync(ReportProposalItem item, ReportWorkbookProposal reviewed, ReportWorkbookCheck? recorded, PendingUpload? upload, CancellationToken cancellationToken)
    {
        if (upload is null
            && recorded is not null
            && string.Equals((reviewed with { Check = reviewed.Check! with { Round = recorded.Round } }).ToJson(), item.NewContent, StringComparison.Ordinal))
        {
            return true;
        }

        string itemId = item.Id;
        string setId = item.SetId;
        string? arguments = item.ArgumentsSha256;
        string content = reviewed.ToJson();
        string version = ReportProposalSet.NewVersion();
        DateTime now = DateTime.UtcNow;
        return await _userData.InTransactionAsync(
            async token =>
            {
                int items = await _userData.Repository<ReportProposalItem>()
                    .GetAll()
                    .Where(row => row.Id == itemId && row.ArgumentsSha256 == arguments && row.Set!.State == ReportProposalSetState.Open)
                    .ExecuteUpdateAsync(row => row.SetProperty(stored => stored.NewContent, content), token);
                if (items == 0)
                {
                    return false;
                }

                if (upload is not null)
                {
                    _pending.Add(upload);
                    _ = await _userData.CompleteAsync(token);
                }

                int sets = await _userData.Repository<ReportProposalSet>()
                    .GetAll()
                    .Where(row => row.Id == setId && row.State == ReportProposalSetState.Open)
                    .ExecuteUpdateAsync(
                        row => row.SetProperty(stored => stored.Version, version).SetProperty(stored => stored.UpdatedAt, now),
                        token);
                return sets == 1;
            },
            static saved => saved,
            cancellationToken);
    }

    /// <summary>
    /// Each changed cell and moved result of a checked file whose value changed, as a cell value
    /// change the stale-text check reads; and, once the file was recalculated, each moved result as
    /// its cell shows it, such as 18.4% to 19.0%, with the label of its row. A date is no figure, so a
    /// cell that shows one is left out.
    /// </summary>
    private static List<TextChange> Changes(ReportProposalItem item, ReportWorkbookCheck check)
    {
        string itemId = item.Id;
        HashSet<string> dates = check.DateCells();
        IEnumerable<(string Cell, string? Old, string? New)> values = check.Cells
            .Select(static cell => (cell.Cell, cell.OldValue, cell.NewValue))
            .Concat(check.MovedResults.Select(static moved => (moved.Cell, moved.OldValue, moved.NewValue)));
        IEnumerable<TextChange> stored = values
            .Where(value => !string.IsNullOrEmpty(value.Old) && !dates.Contains(value.Cell) && !string.Equals(value.Old, value.New, StringComparison.Ordinal))
            .Select(value => new TextChange(string.Format(CultureInfo.InvariantCulture, WORKBOOK_CHANGE, itemId, value.Cell), value.Old, value.New ?? string.Empty) { IsCellValue = true, Cell = value.Cell, Label = check.RowLabels.GetValueOrDefault(value.Cell), WorkbookId = item.TargetId });
        IEnumerable<TextChange> shown = check.Shown
            .Where(static value => !value.IsDate && !string.IsNullOrEmpty(value.OldValue) && !string.Equals(value.OldValue, value.NewValue, StringComparison.Ordinal))
            .Select((value, index) => new TextChange(string.Format(CultureInfo.InvariantCulture, WORKBOOK_CHANGE, itemId, value.Cell), value.OldValue, value.NewValue ?? string.Empty)
            {
                IsCellShown = true,
                Cell = value.Cell,
                IsOneOfMany = index >= ReportWorkbookCheck.MAX_MOVED_RESULTS,
                Label = check.RowLabels.GetValueOrDefault(value.Cell),
                WorkbookId = item.TargetId,
            });
        return [.. stored, .. shown];
    }

    private static byte[] ArrayOf(ReadOnlyMemory<byte> content)
    {
        return MemoryMarshal.TryGetArray(content, out ArraySegment<byte> segment) && segment is { Array: not null, Offset: 0 } && segment.Count == segment.Array.Length
            ? segment.Array
            : content.ToArray();
    }

    /// <summary>The spaces and punctuation of a label. A percent sign and the minus of a number stay, since they tell two rows apart.</summary>
    [GeneratedRegex(@"(?!-\d|%)[\s\p{P}]")]
    private static partial Regex LabelPunctuationRegex();

    /// <summary>What the stale check searches of one workbook: its text cells, and its typed numbers that are distinctive, with the label of each one's row.</summary>
    private sealed record SearchedCells(IReadOnlyList<WorkbookTextCell> Texts, IReadOnlyList<WorkbookNumberCell> Numbers, IReadOnlyDictionary<string, string> NumberLabels);

    /// <summary>The run's output workbooks of one turn, and the searched cells of each stored one read so far; null for one that could not be read.</summary>
    private sealed record TurnTextCells(IReadOnlyList<RunDocument> Workbooks)
    {
        public Dictionary<string, SearchedCells?> Cells { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>What one item's check found: the proposal as it now stands, its recorded check (null when the item changed while it was checked), its findings and its warnings.</summary>
    private sealed record Reviewed(ReportWorkbookProposal Proposal, ReportWorkbookCheck? Check, IReadOnlyList<string> Findings, IReadOnlyList<string> Warnings)
    {
        /// <summary>The bytes of the file that passed this round; null when none did.</summary>
        public ReadOnlyMemory<byte>? Content { get; init; }
    }

    private sealed record Checked(bool Passed, IReadOnlyList<string> Findings, IReadOnlyList<ChangedCell> Cells, IReadOnlyList<MovedResult> MovedResults)
    {
        public IReadOnlyList<string> Warnings { get; init; } = [];

        public bool Missing { get; init; }

        public RunDocument? Original { get; init; }

        public ReadOnlyMemory<byte> File { get; init; }

        public string? Sha256 { get; init; }

        public MediaType? MediaType { get; init; }

        public bool Recalculated { get; init; }

        public int? MovedResultCount { get; init; }

        public IReadOnlyList<ReportShownValue> Shown { get; init; } = [];

        public IReadOnlyList<ReportKeptCell> KeptCells { get; init; } = [];

        public string? UnconfirmedNotice { get; init; }

        public IReadOnlyList<string> Headline { get; init; } = [];

        public string? UnavailableReason { get; init; }

        public CellReading Reading { get; init; } = CellReading.None;

        public static Checked Failed(string finding) => new(false, [finding], [], []);
    }
}

/// <summary>What the two workbooks say about the cells a check lists, for the analyst: what each row and column is called, the values as the cells show them, the results to read first, and the cells beside each new one.</summary>
internal sealed record CellReading(
    IReadOnlyDictionary<string, string> RowLabels,
    IReadOnlyDictionary<string, string> ColumnHeadings,
    IReadOnlyList<ReportShownValue> StoredShown,
    IReadOnlyList<ReportKeyResult> KeyResults,
    IReadOnlyList<WorkbookShownCell> Beside)
{
    private const int MAX_BESIDE_PER_CELL = 3;
    private const int MAX_CELLS_WITH_BESIDE = 100;

    public static CellReading None { get; } = new(new Dictionary<string, string>(), new Dictionary<string, string>(), [], [], []);

    /// <param name="edited">Inia's file; null when it did not pass the cell check, so only the original is read.</param>
    public static CellReading Of(
        WorkbookFacts? original,
        WorkbookFacts? edited,
        IReadOnlyList<ChangedCell> cells,
        IReadOnlyList<MovedResult> movedResults,
        IReadOnlyList<ReportKeyResult> keyResults,
        bool recalculated)
    {
        if (original is null)
        {
            return None;
        }

        List<MovedResult> moved = [.. movedResults.Take(ReportWorkbookCheck.MAX_MOVED_RESULTS)];
        List<string> listed = [.. cells.Select(static cell => cell.Cell).Concat(moved.Select(static result => result.Cell)).Concat(keyResults.Select(static result => result.Cell)).Distinct(StringComparer.Ordinal)];
        List<string> labelled = [.. listed, .. movedResults.Take(ReportWorkbookCheck.MAX_SHOWN).Skip(moved.Count).Select(static result => result.Cell)];
        Dictionary<string, string> labels = new(original.RowLabels(labelled), StringComparer.Ordinal);
        foreach ((string cell, string label) in edited?.RowLabels(labelled.Where(cell => !labels.ContainsKey(cell))) ?? new Dictionary<string, string>())
        {
            labels[cell] = label;
        }

        IEnumerable<(string Cell, string? Old, string? New)> stored = cells.Select(static cell => (cell.Cell, cell.OldValue, cell.NewValue));
        if (!recalculated)
        {
            stored = stored.Concat(moved.Select(static result => (result.Cell, result.OldValue, result.NewValue)));
        }

        return new CellReading(
            labels,
            (edited ?? original).ColumnHeadings([.. listed, .. BesideOf(edited, cells).Select(static beside => beside.Cell)]),
            [.. stored.Select(value => new ReportShownValue(value.Cell, original.ShownIn(value.Cell, value.Old), (edited ?? original).ShownIn(value.Cell, value.New)))],
            keyResults,
            BesideOf(edited, cells));
    }

    private static IReadOnlyList<WorkbookShownCell> BesideOf(WorkbookFacts? edited, IReadOnlyList<ChangedCell> cells)
    {
        return edited?.FilledBefore(
            cells.Where(static cell => cell is { OldValue: null, OldFormula: null, NewValue: not null }).Select(static cell => cell.Cell).Take(MAX_CELLS_WITH_BESIDE),
            MAX_BESIDE_PER_CELL) ?? [];
    }
}

/// <param name="Findings">What Inia is told about the turn's workbook files, one line each, unnumbered; each one is reason for another round.</param>
/// <param name="AllChanges">The values each checked workbook of the set changed, as text changes.</param>
/// <param name="OwnChanges">The values the turn's own checked workbooks changed.</param>
public sealed record WorkbookRoundReview(IReadOnlyList<string> Findings, IReadOnlyList<TextChange> AllChanges, IReadOnlyList<TextChange> OwnChanges)
{
    /// <summary>The cell check's warnings on the turn's files, sent to Inia only in a round that something else starts.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>The lines the set's checked workbooks put at its top for Accept to confirm, in item order.</summary>
    public IReadOnlyList<string> Headline { get; init; } = [];

    /// <summary>The bytes of each file that passed this round, by the output workbook it changes.</summary>
    public IReadOnlyDictionary<string, ReadOnlyMemory<byte>> CheckedFiles { get; init; } = new Dictionary<string, ReadOnlyMemory<byte>>();
}

/// <summary>A cell of one of the run's workbooks that still states what a change replaces. A cell that states several replaced figures has one entry for each.</summary>
/// <param name="Workbook">The workbook's name.</param>
/// <param name="Cell">The cell with its sheet.</param>
/// <param name="Figure">The figure it still states; null when it holds the whole old text of a changed paragraph.</param>
public sealed record StaleWorkbookCell(string Workbook, string Cell, string? Figure)
{
    /// <summary>The document id of the workbook, since two workbooks can share a name.</summary>
    public string? WorkbookId { get; init; }

    /// <summary>The figure in the form the cell's text writes it (<see cref="StaleFigure.WrittenAs"/>).</summary>
    public string? WrittenAs { get; init; }

    /// <summary>True for a typed number that copies a figure of another workbook; false for a text cell.</summary>
    public bool IsCopy { get; init; }

    /// <summary>For a copy, what its figure is now, or each value it may be with its row's label; null when that is not known.</summary>
    public string? NewFigure { get; init; }
}

/// <summary>What the search of the run's workbooks found.</summary>
/// <param name="Cells">The cells that still state what the changes replace.</param>
/// <param name="Unread">The name of each workbook that could not be read.</param>
/// <param name="WereListed">False when the run's workbooks could not be listed, so some were not searched.</param>
public sealed record StaleWorkbookCells(IReadOnlyList<StaleWorkbookCell> Cells, IReadOnlyList<string> Unread, bool WereListed)
{
    public static StaleWorkbookCells None { get; } = new([], [], true);
}

/// <summary>One finding for Inia about stale workbook cells, and the cells it names.</summary>
public sealed record StaleCellLine(string Text, IReadOnlyList<StaleWorkbookCell> Cells);

/// <summary>The run's documents a report's reader sees, read once per round end however many workbook items it checks.</summary>
internal sealed class RoundDocuments
{
    private readonly RunDocumentStager _documents;
    private readonly string _organizationId;
    private readonly string _executionId;
    private List<RunDocument>? _found;

    public RoundDocuments(RunDocumentStager documents, string organizationId, string executionId)
    {
        _documents = documents;
        _organizationId = organizationId;
        _executionId = executionId;
    }

    /// <summary>The output workbook <paramref name="workbookId"/> names, as <see cref="ProposeWorkbookEditCommandHandler.WorkbookAsync"/> finds it; null when there is none.</summary>
    public async Task<RunDocument?> WorkbookAsync(string workbookId, CancellationToken cancellationToken)
    {
        _found ??= await _documents.ReportDocumentsAsync(_organizationId, _executionId, static _ => false, cancellationToken) ?? [];
        return ProposeWorkbookEditCommandHandler.WorkbookIn(_found, workbookId);
    }
}
