using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;
using IniaAi.Configuration.Platform;
using IniaAi.Core.Workflows.Annotations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The check at the end of each round of a report turn. When the turn's own changes replace a
/// figure that another paragraph or a table of the report still states (<see cref="StaleFigures"/>),
/// the gate sends Inia the places as numbered lines in another round of the same turn, up to
/// <see cref="EXTRA_ROUNDS"/> more, and only while a round finds something it has not sent before.
/// The lines not sent before come first and tables come last, each table on one line, so a line cut
/// from a long round goes in the next one. A table alone sends no round, because Inia cannot change
/// a table. In that round
/// Inia updates a paragraph, or answers <c>KEEP F1</c> for a place whose figure means something
/// else; that figure of that place leaves the analyst's sentence, while any other replaced figure
/// the place states stays in it, and the line never reaches the analyst. After
/// each round the set keeps one sentence for the analyst while a place still states a figure the
/// set replaces, and none once every place agrees or was kept. A message that joins an earlier
/// request's open set is checked for its own changes only, so the earlier request's leftover never
/// starts a round, though it stays in the sentence. Before the figures, the workbook check
/// (<see cref="ReportWorkbookGate"/>) reads the files of the turn's workbook proposals: its findings
/// also send the extra round, and the values a checked workbook changes count as replaced figures.
/// A cell of the run's workbooks that still states a replaced figure, a text or a typed copy in another
/// workbook, joins the analyst's sentence while it does, and is a workbook finding for Inia when the
/// turn may propose a workbook change. A long number that a workbook change replaced and Inia kept in
/// a place has a sentence of its own for the analyst.
/// A figure Inia keeps in a place stays kept there for the rest of the turn, and
/// for later messages until another change of the set replaces it too (<see cref="ReportKeptFigure"/>).
/// A message that changed nothing in the set leaves the set, its sentence and its version as they are.
/// When a round gets another one, the gate stores the set as this check left it with the set
/// (<see cref="ReportCheckedDraft"/>), and removes that once the next check finishes, so a draft
/// whose later round was lost is never accepted as it is.
/// The lines the checked workbooks put at the top of the set are stored as its headline warning,
/// which Accept must confirm. The gate logs ids and counts only.
/// </summary>
public sealed partial class ReportFigureGate
{
    /// <summary>The rounds Inia gets to update the places the check finds, after its first.</summary>
    public const int EXTRA_ROUNDS = 3;

    /// <summary>The rounds of one turn, the first included, as the shared runner counts them.</summary>
    public const int MAX_ROUNDS = 1 + EXTRA_ROUNDS;

    public const string MESSAGE_RESOURCE = "report-agent-figure-check.md";

    private const string PLACES_SLOT = "{places}";
    private const string PARAGRAPH_LINE = "[F{0}] Paragraph {1} ({2}) still states {3}.";
    private const string TABLE_LINE = "[F{0}] Table {1} ({2}) still states {3}.";
    private const string FIGURE_SEPARATOR = ", ";
    private const string MORE_FIGURES = "{0} and {1} more";
    private const int MAX_TABLE_FIGURES = 5;
    private const int MAX_LINES = 40;
    private const string ROUND_PARTS_SEPARATOR = "\n\n";
    internal const string HEADLINE_SEPARATOR = " ";
    private const string PLACE_KEY = "{0}|{1}";
    private const string CELL_KEY = "{0}|{1}|{2}";

    private static readonly Lazy<string> _message = new(() => ReportAgentConversationConsumer.ReadResource(MESSAGE_RESOURCE));

    private readonly IUserDataUnitOfWork _userData;
    private readonly ReportWorkbookGate _workbooks;
    private readonly ILogger<ReportFigureGate> _logger;

    /// <summary>The lines each turn's extra round was sent, in their numbered order, with the figures each names, so its KEEP lines can be read.</summary>
    private readonly Dictionary<string, IReadOnlyList<IReadOnlyList<StaleFigure>>> _sent = new(StringComparer.Ordinal);

    /// <summary>Every line each turn's extra rounds have sent, so a round that finds nothing new ends the turn.</summary>
    private readonly Dictionary<string, HashSet<string>> _seen = new(StringComparer.Ordinal);

    private readonly bool _workbookEditsOffered;

    public ReportFigureGate(IUserDataUnitOfWork userData, ReportWorkbookGate workbooks, IOptions<AgentRuntimeSettings> runtime, ILogger<ReportFigureGate> logger)
        : this(userData, workbooks, ReportAgentTools.Offered(runtime.Value.McpServerUrl).Contains(ReportAgentTools.PROPOSE_WORKBOOK_EDIT), logger)
    {
    }

    /// <param name="workbookEditsOffered">True when a turn may propose a workbook change, so a stale workbook cell is Inia's to fix.</param>
    internal ReportFigureGate(IUserDataUnitOfWork userData, ReportWorkbookGate workbooks, bool workbookEditsOffered, ILogger<ReportFigureGate> logger)
    {
        _userData = userData;
        _workbooks = workbooks;
        _workbookEditsOffered = workbookEditsOffered;
        _logger = logger;
    }

    public async Task<AgentConversationRoundReview> ReviewAsync(
        AgentConversationTurn turn,
        string organizationId,
        string executionId,
        AgentConversationRound round,
        CancellationToken cancellationToken)
    {
        try
        {
            return await CheckAsync(turn, organizationId, executionId, round, cancellationToken);
        }
        catch
        {
            // A stop may have cut a save short, whose rows would go in again with the repeated check's.
            // SQL Server reports a cancelled save as a failed one, so any failure counts.
            _userData.ClearChangeTracker();
            throw;
        }
    }

    private async Task<AgentConversationRoundReview> CheckAsync(
        AgentConversationTurn turn,
        string organizationId,
        string executionId,
        AgentConversationRound round,
        CancellationToken cancellationToken)
    {
        ReportProposalSet? set = await SetOfAsync(turn.Id, organizationId, executionId, cancellationToken);
        if (set is null || !ReportProposalSetViews.WritingTurnIds(set).Contains(turn.Id))
        {
            return await FinishAsync(turn.Id, cancellationToken);
        }

        WorkbookRoundReview workbooks = await _workbooks.ReviewAsync(turn, organizationId, executionId, set, round, cancellationToken);
        List<ReportProposalItem> paragraphs = [.. set.Items.Where(static item => item.Kind == ReportProposalItemKind.Paragraph)];
        List<TextChange> all = [.. paragraphs.Select(static item => new TextChange(item.TargetId, item.OldContent, item.NewContent)), .. workbooks.AllChanges];
        List<TextChange> own = set.TurnId == turn.Id
            ? all
            : [.. paragraphs.Where(item => item.TurnId == turn.Id).Select(static item => new TextChange(item.TargetId, item.OldContent, item.NewContent)), .. workbooks.OwnChanges];
        List<ReportTextPlace> report = StaleFigures.ReplaceAFigure(all)
            ? await StaleFigures.ReportAsync(_userData, organizationId, executionId, cancellationToken)
            : [];

        List<ReportKeptFigure> stored = ReportKeptFigure.In(set);
        IReadOnlyList<StaleFigure> answered = _sent.TryGetValue(turn.Id, out IReadOnlyList<IReadOnlyList<StaleFigure>>? sent) ? [.. Kept(round.Answer, sent)] : [];
        List<ReportKeptFigure> kept = StillKept(stored, answered, turn.Id, all);
        if (!string.Equals(ReportKeptFigure.ToJson(stored), ReportKeptFigure.ToJson(kept), StringComparison.Ordinal))
        {
            await KeepAsync(set, kept, cancellationToken);
        }

        List<StaleFigure> places = StaleFigures.Find(report, all);
        List<StaleFigure> unkept = Unkept(places, kept);
        StaleWorkbookCells cells = await _workbooks.StaleCellsAsync(turn.Id, organizationId, executionId, all, all, workbooks.CheckedFiles, set, cancellationToken);
        string? notice = Joined(
            OldFigureNotice.ForUnanswered(unkept, StaleFigureCause.Set, cells.Cells, _workbookEditsOffered),
            OldFigureNotice.ForKept([.. places.Except(unkept).Where(found => IsOfAWorkbook(found, all))]),
            OldFigureNotice.ForUnread(cells.Unread, cells.WereListed));
        HashSet<string> seen = _seen.TryGetValue(turn.Id, out HashSet<string>? earlier) ? earlier : [];
        List<StaleCellLine> cellLines = [];
        if (_workbookEditsOffered && !round.IsLastRound)
        {
            StaleWorkbookCells ours = ReferenceEquals(own, all)
                ? cells
                : await _workbooks.StaleCellsAsync(turn.Id, organizationId, executionId, own, all, workbooks.CheckedFiles, set, cancellationToken);
            cellLines = [.. ReportWorkbookGate.Lines([.. ours.Cells.Where(cell => !seen.Contains(KeyOf(cell)))])];
        }

        string? headline = HeadlineWarning(workbooks.Headline);
        if (!string.Equals(set.FigureNotice, notice, StringComparison.Ordinal) || !string.Equals(set.HeadlineWarning, headline, StringComparison.Ordinal))
        {
            await RecordAsync(set.Id, notice, headline, cancellationToken);
        }

        List<StaleFigure> stale = ReferenceEquals(own, all) ? unkept : Unkept(StaleFigures.Find(report, own, all), kept);
        int stalePlaces = stale.DistinctBy(static found => found.ParagraphId).Count();
        int staleParagraphs = stale.Where(static found => !found.IsTable).DistinctBy(static found => found.ParagraphId).Count();
        bool anythingNew = cellLines.Count > 0 || workbooks.Findings.Any(line => !seen.Contains(line)) || stale.Exists(found => !found.IsTable && !seen.Contains(KeyOf(found)));
        // A cell check warning never starts a round alone: it rides along with a finding or a stale place.
        bool again = anythingNew && !round.IsLastRound;
        _logger.LogInformation(
            "Report turn {TurnId} round {Round}: {Paragraphs} paragraph(s) and {Tables} table(s) still state a figure set {SetId} replaces, {Kept} figure(s) kept; {Next}",
            turn.Id,
            round.Round,
            staleParagraphs,
            stalePlaces - staleParagraphs,
            set.Id,
            kept.Count,
            again ? "Inia gets another round" : "the turn ends");

        if (!again)
        {
            return await FinishAsync(turn.Id, cancellationToken);
        }

        List<IReadOnlyList<StaleFigure>> lines = staleParagraphs > 0 ? Lines(stale, seen) : [];
        _sent[turn.Id] = lines;
        // A stale cell is sent once: Inia may leave it on purpose, and the analyst's sentence still names it.
        ILookup<bool, StaleCellLine> sentBefore = workbooks.Findings.Select(static finding => new StaleCellLine(finding, [])).ToLookup(line => seen.Contains(line.Text));
        List<StaleCellLine> sentLines = [.. sentBefore[false].Concat(cellLines).Concat(sentBefore[true]).Take(ReportWorkbookGate.MAX_LINES)];
        List<string> sentFindings = [.. sentLines.Select(static line => line.Text)];
        List<string> workbookLines = [.. sentFindings, .. workbooks.Warnings];
        seen.UnionWith(sentLines.Where(static line => line.Cells.Count == 0).Select(static line => line.Text));
        seen.UnionWith(sentLines.SelectMany(static line => line.Cells).Select(KeyOf));
        seen.UnionWith(lines.SelectMany(static line => line).Select(KeyOf));
        _seen[turn.Id] = seen;
        await StoreCheckedAsync(set.Id, turn.Id, cancellationToken);
        string message = (workbookLines.Count > 0, lines.Count > 0) switch
        {
            (true, true) => ReportWorkbookGate.Message(workbookLines) + ROUND_PARTS_SEPARATOR + Message(lines),
            (true, false) => ReportWorkbookGate.Message(workbookLines),
            _ => Message(lines),
        };
        return AgentConversationRoundReview.Continue(message);
    }

    /// <summary>The headline warning of a set whose checked workbooks put <paramref name="lines"/> at its top; null when there are none.</summary>
    internal static string? HeadlineWarning(IEnumerable<string> lines)
    {
        string joined = string.Join(HEADLINE_SEPARATOR, lines.Distinct(StringComparer.Ordinal));
        return joined.Length == 0 ? null : joined;
    }

    /// <summary>True when a workbook change of the draft replaces the figure of <paramref name="found"/>.</summary>
    private static bool IsOfAWorkbook(StaleFigure found, List<TextChange> changes)
    {
        ReportTextPlace[] stating = [new(found.ParagraphId, string.Empty, IsTable: false, [found.Figure])];
        return StaleFigures.Find(stating, [.. changes.Where(static change => change.WorkbookId is not null)]).Count > 0;
    }

    private static string? Joined(params string?[] sentences)
    {
        string joined = string.Join(HEADLINE_SEPARATOR, sentences.OfType<string>());
        return joined.Length == 0 ? null : joined;
    }

    /// <summary>Ends the turn's rounds and drops what the gate kept for them.</summary>
    private async Task<AgentConversationRoundReview> FinishAsync(string turnId, CancellationToken cancellationToken)
    {
        if (_seen.ContainsKey(turnId))
        {
            await ForgetCheckedAsync(turnId, cancellationToken);
        }

        _ = _seen.Remove(turnId);
        _ = _sent.Remove(turnId);
        _workbooks.Forget(turnId);
        return AgentConversationRoundReview.Finish;
    }

    private static string KeyOf(StaleFigure found)
    {
        return string.Format(CultureInfo.InvariantCulture, PLACE_KEY, found.ParagraphId, found.Figure);
    }

    private static string KeyOf(StaleWorkbookCell cell)
    {
        return string.Format(CultureInfo.InvariantCulture, CELL_KEY, cell.WorkbookId, cell.Cell, cell.Figure);
    }

    /// <summary>
    /// The lines of the next round, at most <see cref="MAX_LINES"/>, each with the figures it names:
    /// one for each figure of a paragraph, those not in <paramref name="seen"/> first, then one for
    /// each table.
    /// </summary>
    private static List<IReadOnlyList<StaleFigure>> Lines(List<StaleFigure> stale, HashSet<string> seen)
    {
        IEnumerable<IReadOnlyList<StaleFigure>> paragraphs = stale
            .Where(static found => !found.IsTable)
            .OrderBy(found => seen.Contains(KeyOf(found)))
            .Select(static found => (IReadOnlyList<StaleFigure>)[found]);
        IEnumerable<IReadOnlyList<StaleFigure>> tables = stale
            .Where(static found => found.IsTable)
            .GroupBy(static found => found.ParagraphId, StringComparer.Ordinal)
            .Select(static table => (IReadOnlyList<StaleFigure>)[.. table]);
        return [.. paragraphs.Concat(tables).Take(MAX_LINES)];
    }

    /// <summary>The figures of a line as it names them: the first few, then a count of the rest.</summary>
    private static string Named(IReadOnlyList<StaleFigure> line)
    {
        string named = string.Join(FIGURE_SEPARATOR, line.Take(MAX_TABLE_FIGURES).Select(static found => found.Figure));
        return line.Count > MAX_TABLE_FIGURES
            ? string.Format(CultureInfo.InvariantCulture, MORE_FIGURES, named, line.Count - MAX_TABLE_FIGURES)
            : named;
    }

    /// <summary>What Inia reads in its next round: the places as numbered lines, then what to do. A heading or a figure stays on its line, whatever it holds.</summary>
    public static string Message(IReadOnlyList<IReadOnlyList<StaleFigure>> sent)
    {
        var lines = new StringBuilder();
        foreach ((IReadOnlyList<StaleFigure> line, int index) in sent.Select(static (line, index) => (line, index)))
        {
            StaleFigure found = line[0];
            _ = lines.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                found.IsTable ? TABLE_LINE : PARAGRAPH_LINE,
                index + 1,
                found.ParagraphId,
                ReportPromptText.OneLine(found.Place),
                ReportPromptText.OneLine(Named(line))));
        }

        return _message.Value.Replace(PLACES_SLOT, lines.ToString().TrimEnd(), StringComparison.Ordinal);
    }

    /// <summary>The answer without its <c>KEEP F1</c> lines, which are for the platform, not the analyst.</summary>
    public static string WithoutKeepLines(string answer)
    {
        return KeepLineRegex().Replace(answer, string.Empty).TrimEnd();
    }

    /// <summary>The line numbers the answer's KEEP lines name, such as 1 for <c>KEEP F1</c>.</summary>
    public static IReadOnlySet<int> KeepNumbers(string answer)
    {
        return KeepLineRegex().Matches(answer)
            .SelectMany(static match => match.Groups["number"].Captures)
            .Select(static number => int.TryParse(number.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0)
            .ToHashSet();
    }

    /// <summary>The figures the lines of <paramref name="sent"/> that the answer keeps name, by the number of their line; an unknown number, and a figure a table's line only counts, is not kept.</summary>
    private static HashSet<StaleFigure> Kept(string answer, IReadOnlyList<IReadOnlyList<StaleFigure>> sent)
    {
        return [.. KeepNumbers(answer)
            .Where(number => number >= 1 && number <= sent.Count)
            .SelectMany(number => sent[number - 1].Take(MAX_TABLE_FIGURES))];
    }

    /// <summary>The entries of <paramref name="stale"/> whose figure Inia did not keep in that place, however a later round writes the figure.</summary>
    private static List<StaleFigure> Unkept(List<StaleFigure> stale, List<ReportKeptFigure> kept)
    {
        return kept.Count == 0
            ? stale
            : [.. stale.Where(found => !kept.Exists(keep => IsKept(keep, found.ParagraphId, found.Figure)))];
    }

    private static bool IsKept(ReportKeptFigure keep, string paragraphId, string figure)
    {
        return keep.ParagraphId == paragraphId && ReplacedFigures.AreTheSame(keep.Figure, figure);
    }

    /// <summary>
    /// The figures kept in the set now: those Inia's <paramref name="answered"/> lines keep, those the
    /// turn kept in an earlier round, and those of an earlier message that no change made since replaces.
    /// </summary>
    private static List<ReportKeptFigure> StillKept(
        List<ReportKeptFigure> stored,
        IReadOnlyList<StaleFigure> answered,
        string turnId,
        List<TextChange> changes)
    {
        List<ReportKeptFigure> earlier = [.. stored.Where(keep => !answered.Any(found => IsKept(keep, found.ParagraphId, found.Figure)))];
        List<ReportKeptFigure> now = [.. answered.Select(found => new ReportKeptFigure(found.ParagraphId, found.Figure, turnId, []))];
        var kept = new List<ReportKeptFigure>();
        foreach (ReportKeptFigure keep in earlier.Concat(now))
        {
            List<string> replacedBy = ReplacedBy(keep, changes);
            if (keep.TurnId == turnId)
            {
                kept.Add(keep with { ReplacedBy = replacedBy });
            }
            else if (!replacedBy.Except(keep.ReplacedBy, StringComparer.Ordinal).Any())
            {
                kept.Add(keep);
            }
        }

        return kept;
    }

    /// <summary>The changes that replace the figure of <paramref name="keep"/>, by the paragraph or the cell each changes.</summary>
    private static List<string> ReplacedBy(ReportKeptFigure keep, List<TextChange> changes)
    {
        return [.. changes
            .Where(change => change.ParagraphId != keep.ParagraphId && StaleFigures.Find([Stating(keep, change)], [change]).Count > 0)
            .Select(static change => change.ParagraphId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>A place that states the kept figure, beside the label of the cell that <paramref name="change"/> changes, because a short figure counts only there.</summary>
    private static ReportTextPlace Stating(ReportKeptFigure keep, TextChange change)
    {
        return new ReportTextPlace(keep.ParagraphId, string.Empty, IsTable: false, [change.Label is null ? keep.Figure : $"{change.Label} {keep.Figure}"]);
    }

    /// <summary>Stores the kept figures with the set. The analyst never sees them, so the set keeps its version.</summary>
    private async Task KeepAsync(ReportProposalSet set, List<ReportKeptFigure> kept, CancellationToken cancellationToken)
    {
        string setId = set.Id;
        string json = ReportKeptFigure.ToJson(kept);
        if (set.Items.Any(static item => item.Kind == ReportProposalItemKind.KeptFigures))
        {
            _ = await _userData.Repository<ReportProposalItem>()
                .GetAll()
                .Where(item => item.SetId == setId && item.Kind == ReportProposalItemKind.KeptFigures)
                .ExecuteUpdateAsync(item => item.SetProperty(row => row.NewContent, json), cancellationToken);
            return;
        }

        _userData.Repository<ReportProposalItem>().Add(ReportKeptFigure.ItemOf(setId, json));
        _ = await _userData.CompleteAsync(cancellationToken);
    }

    private Task<int> ForgetCheckedAsync(string turnId, CancellationToken cancellationToken)
    {
        return _userData.Repository<ReportProposalItem>()
            .GetAll()
            .Where(item => item.Kind == ReportProposalItemKind.CheckedDraft && item.TargetId == turnId)
            .ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>
    /// Stores the set as it is now, with what this check wrote, in place of what the turn's earlier
    /// check stored. Until the new state is in, the earlier one still blocks the draft.
    /// </summary>
    private async Task StoreCheckedAsync(string setId, string turnId, CancellationToken cancellationToken)
    {
        ReportProposalSet set = await _userData.Repository<ReportProposalSet>()
            .GetAll()
            .AsNoTracking()
            .Include(static row => row.Items)
            .SingleAsync(row => row.Id == setId, cancellationToken);
        ReportProposalItem now = ReportCheckedDraft.Of(set).ItemOf(setId, turnId);
        List<ReportProposalItem> earlier = await _userData.Repository<ReportProposalItem>()
            .GetAll()
            .Where(item => item.Kind == ReportProposalItemKind.CheckedDraft && item.TargetId == turnId)
            .ToListAsync(cancellationToken);
        if (earlier.Find(item => item.SetId == setId) is { } same)
        {
            same.NewContent = now.NewContent;
            same.BaseSha256 = now.BaseSha256;
            same.ArgumentsSha256 = now.ArgumentsSha256;
        }
        else
        {
            _userData.Repository<ReportProposalItem>().Add(now);
        }

        _userData.Repository<ReportProposalItem>().RemoveRange(earlier.Where(item => item.SetId != setId));
        _ = await _userData.CompleteAsync(cancellationToken);
        _userData.ClearChangeTracker();
    }

    /// <summary>
    /// The open set the turn's proposals went to: the draft the message joined while it stays open,
    /// otherwise the turn's own; null when the turn proposed nothing or the set is no longer open.
    /// </summary>
    private async Task<ReportProposalSet?> SetOfAsync(string turnId, string organizationId, string executionId, CancellationToken cancellationToken)
    {
        string? joined = await _userData.Repository<ReportAgentTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.TurnId == turnId)
            .Select(static row => row.ProposalSetId)
            .SingleOrDefaultAsync(cancellationToken);
        IQueryable<ReportProposalSet> sets = _userData.Repository<ReportProposalSet>()
            .GetAll()
            .AsNoTracking()
            .Include(static row => row.Items)
            .Where(row => row.OrganizationId == organizationId
                && row.WorkflowExecutionId == executionId
                && row.State == ReportProposalSetState.Open);
        List<ReportProposalSet> open = await sets.Where(row => row.Id == joined || row.TurnId == turnId).ToListAsync(cancellationToken);
        return open.Find(row => row.Id == joined) ?? open.Find(row => row.TurnId == turnId);
    }

    /// <summary>Stores the sentence and the headline warning with the set while it is open, and renews its version, since the set the analyst sees changed.</summary>
    private Task<int> RecordAsync(string setId, string? notice, string? headline, CancellationToken cancellationToken)
    {
        string version = ReportProposalSet.NewVersion();
        DateTime now = DateTime.UtcNow;
        return _userData.Repository<ReportProposalSet>()
            .GetAll()
            .Where(row => row.Id == setId && row.State == ReportProposalSetState.Open)
            .ExecuteUpdateAsync(
                row => row
                    .SetProperty(set => set.FigureNotice, notice)
                    .SetProperty(set => set.HeadlineWarning, headline)
                    .SetProperty(set => set.Version, version)
                    .SetProperty(set => set.UpdatedAt, now),
                cancellationToken);
    }

    /// <summary>
    /// A line that holds only KEEP and its numbers, such as <c>KEEP F1</c> or <c>KEEP F1, F2</c>,
    /// after an optional list marker, in optional bold or code marks, with an optional full stop.
    /// </summary>
    [GeneratedRegex(@"^[ \t]*(?:[-*+][ \t]+|\d+[.)][ \t]+)?(?:\*\*|__|`)?[ \t]*KEEP[ \t]+F(?<number>\d+)(?:[ \t]*,[ \t]*F(?<number>\d+))*[ \t]*(?:\*\*|__|`)?[ \t]*\.?[ \t]*(?:\r?\n|$)", RegexOptions.Multiline)]
    private static partial Regex KeepLineRegex();
}
