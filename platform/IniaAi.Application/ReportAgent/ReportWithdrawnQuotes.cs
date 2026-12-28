using System.Globalization;
using IniaAi.Common;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Enums;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Finds the paragraphs of a draft that may still quote a workbook change the draft withdrew: one
/// whose draft text states a value that only the withdrawn change gave, of its cell or of a result
/// it moved, and one that the change named as quoting it and that nobody has written again since. A
/// value the workbook still gives, or that the report's own text already stated, does not count.
/// </summary>
public static class ReportWithdrawnQuotes
{
    private const int NAMED_PLACES = 3;
    private const string AND = " and ";
    private const string LIST_SEPARATOR = ", ";
    private const string UNNAMED = "a paragraph";

    /// <summary>
    /// What the draft has withdrawn once <paramref name="request"/> replaces <paramref name="before"/>:
    /// what it had withdrawn already and what this call withdraws, without the cells the call lists
    /// again; null when nothing is left.
    /// </summary>
    public static ReportWithdrawnChange? Of(ReportWorkbookProposal before, ProposeWorkbookEditCommand request, ReportProposalSet set, string turnId)
    {
        IReadOnlyList<string> withdrawnNow = request.WithdrawnCells ?? [];
        HashSet<string> listed = ReportWorkbookProposal.CellKeys(request.Cells);
        List<string> cells = [.. (before.Withdrawn?.Cells ?? [])
            .Concat(withdrawnNow)
            .DistinctBy(ReportWorkbookProposal.CellKey, StringComparer.OrdinalIgnoreCase)
            .Where(cell => !listed.Contains(ReportWorkbookProposal.CellKey(cell)))];
        if (cells.Count == 0)
        {
            return null;
        }

        IEnumerable<ReportWithdrawnValue> values = before.Withdrawn?.Values ?? [];
        IEnumerable<ReportQuotingParagraph> quoting = before.Withdrawn?.Quoting ?? [];
        if (withdrawnNow.Count > 0)
        {
            values = values.Concat(new[] { before.Check, before.Earlier?.Proposal.Check }.OfType<ReportWorkbookCheck>().SelectMany(NewValues));
            quoting = quoting.Concat(set.Items
                .Where(item => item.Kind == ReportProposalItemKind.Paragraph
                    && before.ParagraphIds.Contains(item.TargetId)
                    && (item.TurnId ?? set.TurnId) != turnId)
                .Select(static item => new ReportQuotingParagraph(item.TargetId, item.NewContent.GetSha256HashLowercase())));
        }

        HashSet<string> already = ReportWorkbookProposal.CellKeys(before.Withdrawn?.Cells ?? []);
        string withdrawnBy = before.Withdrawn is { } earlier && withdrawnNow.All(cell => already.Contains(ReportWorkbookProposal.CellKey(cell)))
            ? earlier.TurnId
            : turnId;
        return new ReportWithdrawnChange(cells, [.. values.Distinct()], [.. quoting.Distinct()], withdrawnBy);
    }

    /// <summary>The paragraph items of the draft that may still quote what <paramref name="proposal"/> withdrew, now that <paramref name="check"/> passed its file.</summary>
    public static List<WithdrawnQuote> Find(ReportWorkbookProposal proposal, ReportWorkbookCheck check, IReadOnlyList<ReportProposalItem> paragraphs)
    {
        if (proposal.Withdrawn is not { } withdrawn)
        {
            return [];
        }

        HashSet<string> still = [.. NewValues(check).Select(static value => value.Value)];
        List<TextChange> gone = [.. withdrawn.Values
            .Where(value => !still.Contains(value.Value))
            .Select(static value => new TextChange(value.Cell, value.Value, string.Empty) { IsCellValue = !value.IsShown })];
        var found = new List<WithdrawnQuote>();
        foreach (ReportProposalItem item in paragraphs)
        {
            HashSet<string> own = [.. Stated(item.TargetId, item.OldContent, gone)];
            List<string> figures = [.. Stated(item.TargetId, item.NewContent, gone).Where(figure => !own.Contains(figure))];
            bool unwritten = !proposal.ParagraphIds.Contains(item.TargetId)
                && withdrawn.Quoting.Contains(new ReportQuotingParagraph(item.TargetId, item.NewContent.GetSha256HashLowercase()));
            if (figures.Count > 0 || unwritten)
            {
                found.Add(new WithdrawnQuote(item.TargetId, figures));
            }
        }

        return found;
    }

    /// <summary>What Inia is told about one such paragraph.</summary>
    public static string ForInia(WithdrawnQuote quote, ReportWorkbookProposal proposal)
    {
        string cells = ReportWorkbookProposal.Named(proposal.Withdrawn!.Cells);
        string next = "Propose the paragraph again without it. When it would only go back to the report's own text, propose its text in report.json, which takes it out of the draft.";
        return quote.Figures.Count > 0
            ? $"Paragraph {quote.ParagraphId} of the draft still states {ReportWorkbookProposal.Named(quote.Figures)}, which {proposal.WorkbookName} gave only while the draft changed {cells}. {next}"
            : $"Paragraph {quote.ParagraphId} of the draft was written to quote {proposal.WorkbookName} while the draft changed {cells}. {next} When it quotes only what the workbook still changes, propose the workbook again and name it in paragraphIds.";
    }

    /// <summary>The line at the top of the draft that Accept asks the analyst to confirm, naming the cells and up to three paragraphs by <paramref name="places"/>.</summary>
    public static string ForAnalyst(ReportWorkbookProposal proposal, IReadOnlyList<string> places)
    {
        List<string> named = [.. places.Take(NAMED_PLACES).Select(static place => place.Length == 0 ? UNNAMED : place)];
        if (places.Count > NAMED_PLACES)
        {
            named.Add(string.Format(CultureInfo.InvariantCulture, "{0} more", places.Count - NAMED_PLACES));
        }

        string listed = named.Count == 1 ? named[0] : string.Join(LIST_SEPARATOR, named[..^1]) + AND + named[^1];
        return $"These changes no longer change {ReportWorkbookProposal.Named(proposal.Withdrawn!.Cells)} in {proposal.WorkbookName}, but the new text of {listed} may still quote that change or a result it moved. Check the text before you accept.";
    }

    private static IEnumerable<string> Stated(string paragraphId, string? content, List<TextChange> gone)
    {
        return StaleFigures.Find([new ReportTextPlace(paragraphId, string.Empty, false, [StaleFigures.Text(content)])], gone).Select(static stale => stale.Figure);
    }

    private static IEnumerable<ReportWithdrawnValue> NewValues(ReportWorkbookCheck check)
    {
        HashSet<string> dates = check.DateCells();
        return check.Cells.Select(static cell => (cell.Cell, cell.NewValue, IsShown: false))
            .Concat(check.MovedResults.Select(static moved => (moved.Cell, moved.NewValue, IsShown: false)))
            .Concat(check.Shown.Select(static shown => (shown.Cell, shown.NewValue, IsShown: true)))
            .Where(value => !string.IsNullOrEmpty(value.NewValue) && !dates.Contains(value.Cell))
            .Select(static value => new ReportWithdrawnValue(value.Cell, value.NewValue!, value.IsShown));
    }
}

/// <summary>A paragraph of the draft that may still quote a withdrawn change, with the withdrawn figures its text states; none when it was only named as quoting the change.</summary>
public sealed record WithdrawnQuote(string ParagraphId, IReadOnlyList<string> Figures);
