using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using IniaAi.Core.Workflows.Annotations;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The stale-text check: after a change of paragraph text (a set of Inia's, a restore from History
/// or the Undo of a set), the places of the report that still state a figure the change replaced.
/// It reads every text paragraph, with the changed text in place of the stored text, and every cell
/// of every report table, by the citations engine's matcher (<see cref="ReplacedFigures"/>): a cell
/// that is a bare number counts when its number is the figure's. A figure a workbook cell showed counts
/// too, a short one only beside the label of its row or another replaced figure. It sees quoted figures only: a
/// claim such as "well above the minimum" is outside it. It runs no model.
/// </summary>
public static partial class StaleFigures
{
    private const string PLACE_SEPARATOR = " · ";
    private const string TABLE = "the table";
    private const string TABLE_IN = "the table in {0}";
    private const string NTH_PARAGRAPH = "{0} (paragraph {1})";
    private const string NTH_TABLE = "{0} (table {1})";
    private const int MIN_DRESSED_DIGITS = 2;

    /// <summary>
    /// The places of <paramref name="report"/> that still state a figure one of <paramref name="changes"/>
    /// replaced, in report order: one entry for each such figure a place states, so a figure Inia
    /// keeps never hides another. A figure written two ways in the changes counts once in a place.
    /// In a text the draft rewrote, a figure another cell moved to is not stale when its own old
    /// place has moved on too (<see cref="MovedInto"/>): when a ratio moves from 1.12 to 1.23 and the next
    /// year's from 1.23 to 1.35, the corrected text rightly states 1.23.
    /// </summary>
    /// <param name="report">The places to search.</param>
    /// <param name="changes">The changes whose replaced figures are searched for.</param>
    /// <param name="draft">Every change of the draft, when <paramref name="changes"/> are only some of them.</param>
    public static List<StaleFigure> Find(IReadOnlyList<ReportTextPlace> report, IReadOnlyList<TextChange> changes, IReadOnlyList<TextChange>? draft = null)
    {
        draft ??= changes;
        List<string> replaced = Replaced(changes);
        List<string> bare = BareReplaced(changes);
        List<ShortFigure> shorts = ShortReplaced(changes);
        if (replaced.Count == 0 && bare.Count == 0 && shorts.Count == 0)
        {
            return [];
        }

        Dictionary<string, TextChange> changed = draft
            .GroupBy(static change => change.ParagraphId, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.Last(), StringComparer.Ordinal);
        List<TextChange>? moved = null;
        Dictionary<(bool IsTable, string Place), int> named = report
            .GroupBy(static place => (place.IsTable, place.Place))
            .ToDictionary(static group => group.Key, static group => group.Count());
        var seen = new Dictionary<(bool IsTable, string Place), int>();
        var found = new List<StaleFigure>();
        foreach (ReportTextPlace place in report)
        {
            (bool IsTable, string Place) key = (place.IsTable, place.Place);
            int position = seen[key] = seen.GetValueOrDefault(key) + 1;
            TextChange? rewritten = place.IsTable ? null : changed.GetValueOrDefault(place.ParagraphId);
            string text = rewritten is null ? string.Join(' ', place.Texts) : Text(rewritten.NewContent);
            List<string> figures;
            if (place.IsTable)
            {
                figures = Distinct(place.Texts.SelectMany(cell => StatedInCell(cell, replaced, bare)));
                figures = Distinct(figures.Concat(Short(text, shorts, figures.Count > 0)));
            }
            else
            {
                string? before = rewritten is null ? place.OldText : Text(rewritten.OldContent);
                List<string> stated = [.. ReplacedFigures.StatedIn(text, replaced)];
                figures = Distinct(stated.Concat(ReplacedFigures.BareStatedIn(bare.Count == 0 ? text : ReplacedFigures.Without(text, stated), bare)));
                figures = Distinct(figures.Concat(Short(text, shorts, figures.Count > 0)));
                if (before is not null && figures.Count > 0)
                {
                    moved ??= MovedCells(draft);
                    figures = [.. figures.Except(MovedInto(figures, before, text, moved), StringComparer.Ordinal)];
                }
            }

            if (figures.Count > 0)
            {
                string name = named[key] == 1
                    ? place.Place
                    : string.Format(CultureInfo.InvariantCulture, place.IsTable ? NTH_TABLE : NTH_PARAGRAPH, place.Place, position);
                found.AddRange(figures.Select(figure => new StaleFigure(place.ParagraphId, name, place.IsTable, figure) { WrittenAs = ReplacedFigures.WrittenIn(text, figure) }));
            }
        }

        return found;
    }

    /// <summary>The figures a table cell states, then the bare numbers it states beside them: the number inside a stated figure is that figure.</summary>
    private static IEnumerable<string> StatedInCell(string cell, List<string> replaced, List<string> bare)
    {
        List<string> stated = [.. ReplacedFigures.StatedInCell(cell, replaced)];
        if (bare.Count == 0 || (stated.Count > 0 && ReplacedFigures.IsBareCell(cell)))
        {
            return stated;
        }

        return stated.Concat(ReplacedFigures.StatedInCell(ReplacedFigures.Without(cell, stated), bare));
    }

    /// <summary>The short figures <paramref name="text"/> states beside the label of their row, or written out in full, or anywhere when it states another replaced figure (<paramref name="besideAnother"/>).</summary>
    private static IEnumerable<string> Short(string text, List<ShortFigure> shorts, bool besideAnother)
    {
        if (shorts.Count == 0)
        {
            return [];
        }

        HashSet<string> written = ReplacedFigures.NumbersIn(text);
        return shorts
            .Where(shown => written.Contains(shown.Digits))
            .Where(shown => (besideAnother && ReplacedFigures.IsStatedShort(text, shown.Figure))
                || ReplacedFigures.IsStatedBesideItsLabel(text, shown.Figure, shown.Label)
                || (!shown.IsOneOfMany && ReplacedFigures.IsWrittenInFull(text, shown.Figure)))
            .Select(static shown => shown.Figure);
    }

    /// <summary>The figures in their order, each once however the changes write it.</summary>
    private static List<string> Distinct(IEnumerable<string> figures)
    {
        List<string> distinct = [];
        foreach (string figure in figures)
        {
            if (!distinct.Exists(earlier => ReplacedFigures.AreTheSame(earlier, figure)))
            {
                distinct.Add(figure);
            }
        }

        return distinct;
    }

    /// <summary>True when one of <paramref name="changes"/> replaces a figure, so the report is worth reading.</summary>
    public static bool ReplaceAFigure(IReadOnlyList<TextChange> changes)
    {
        return Replaced(changes).Count > 0 || BareReplaced(changes).Count > 0 || ShortReplaced(changes).Count > 0;
    }

    /// <summary>
    /// The places of the run's report that still state a figure one of <paramref name="changes"/>
    /// replaced. The report is read only when a change replaced a figure.
    /// </summary>
    public static async Task<List<StaleFigure>> FindAsync(
        IUserDataUnitOfWork userData,
        string organizationId,
        string workflowExecutionId,
        IReadOnlyList<TextChange> changes,
        CancellationToken cancellationToken)
    {
        if (Replaced(changes).Count == 0)
        {
            return [];
        }

        return Find(await ReportAsync(userData, organizationId, workflowExecutionId, cancellationToken), changes);
    }

    /// <summary>The run's text paragraphs and tables, in report order, each with the text the check reads.</summary>
    public static async Task<List<ReportTextPlace>> ReportAsync(
        IUserDataUnitOfWork userData,
        string organizationId,
        string workflowExecutionId,
        CancellationToken cancellationToken)
    {
        var rows = await userData.Repository<ReportParagraph>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.Section.WorkflowReport.WorkflowExecutionId == workflowExecutionId
                && row.Section.WorkflowReport.OrganizationId == organizationId
                && !row.IsDeleted
                && !row.Section.IsDeleted
                && !row.Section.WorkflowReport.IsDeleted
                && (row.Kind == ReportParagraphKind.Paragraph || row.Kind == ReportParagraphKind.Table))
            .OrderBy(static row => row.Section.Order)
            .ThenBy(static row => row.Order)
            .Select(static row => new { row.Id, row.Kind, row.Content, row.Subtitle, Section = row.Section.Title, row.TablePayload })
            .ToListAsync(cancellationToken);

        return [.. rows.Select(static row => row.Kind == ReportParagraphKind.Table
            ? new ReportTextPlace(row.Id, TablePlace(row.Section, row.Subtitle), true, [.. (row.TablePayload?.TableData ?? []).SelectMany(static cells => cells).Where(static cell => !string.IsNullOrWhiteSpace(cell))])
            : new ReportTextPlace(row.Id, Place(row.Section, row.Subtitle), false, [Text(row.Content)]))];
    }

    /// <summary>A paragraph's text as the check reads it: its tags taken out and its character references read.</summary>
    public static string Text(string? content)
    {
        return string.IsNullOrEmpty(content) ? string.Empty : WebUtility.HtmlDecode(TagRegex().Replace(content, " "));
    }

    /// <summary>A paragraph named as the analyst sees it: "Section · Subheading", or whichever of the two it has.</summary>
    public static string Place(string? section, string? subheading)
    {
        return string.Join(PLACE_SEPARATOR, new[] { section, subheading }.Where(static part => !string.IsNullOrWhiteSpace(part)));
    }

    private static string TablePlace(string? section, string? subheading)
    {
        string place = Place(section, subheading);
        return place.Length == 0 ? TABLE : string.Format(CultureInfo.InvariantCulture, TABLE_IN, place);
    }

    /// <summary>Every figure a change of text replaced, once, in the order of the changes.</summary>
    private static List<string> Replaced(IReadOnlyList<TextChange> changes)
    {
        return [.. changes
            .Where(static change => !change.IsCellValue)
            .SelectMany(static change => change.IsCellShown
                ? ShownFigure(change, CellFigureStrength.WithItsUnit)
                : ReplacedFigures.Between(Text(change.OldContent), Text(change.NewContent)))
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>One change for each workbook cell whose replaced value is a figure, as the cell shows it when that is known.</summary>
    private static List<TextChange> MovedCells(IReadOnlyList<TextChange> draft)
    {
        return [.. draft
            .Where(static change => change.IsCellShown
                ? ReplacedFigures.ShownReplaced(change.OldContent, change.NewContent, MIN_DRESSED_DIGITS) is not null
                : change.IsCellValue && ReplacedFigures.BareReplaced(change.OldContent, change.NewContent) is not null)
            .GroupBy(static change => change.ParagraphId, StringComparer.Ordinal)
            .Select(static cell => cell.FirstOrDefault(static change => change.IsCellShown) ?? cell.First())];
    }

    /// <summary>
    /// Those of <paramref name="figures"/> that a rewritten text states as the new value of a cell whose old
    /// value it held. Not one the old text held itself, unless that one's own new value is stated too; none
    /// when the figures only stayed as they were; and none more often than the old text held the values that moved there. Where equal
    /// values moved apart, the label of the row decides. A doubt counts as stale: Inia can keep the figure.
    /// </summary>
    private static List<string> MovedInto(List<string> figures, string before, string after, List<TextChange> moved)
    {
        var expected = new Dictionary<string, int>(StringComparer.Ordinal);
        List<string> replaced = [];
        bool changed = false;
        foreach (IGrouping<string, TextChange> held in moved.GroupBy(static cell => cell.OldContent!.Trim(), StringComparer.Ordinal))
        {
            int count = ReplacedFigures.CountIn(before, held.Key);
            if (count == 0)
            {
                continue;
            }

            changed |= ReplacedFigures.CountIn(after, held.Key) != count;
            List<TextChange> named = [.. held.Where(cell => ReplacedFigures.IsStatedBesideItsLabel(before, held.Key, cell.Label))];
            List<string> values = [.. (named.Count > 0 ? named : held.AsEnumerable()).Select(static cell => cell.NewContent.Trim()).Distinct(StringComparer.Ordinal)];
            if (!values.Exists(value => ReplacedFigures.CountIn(after, value) > 0))
            {
                continue;
            }

            replaced.Add(held.Key);
            changed |= values.Exists(value => ReplacedFigures.CountIn(before, value) != ReplacedFigures.CountIn(after, value));
            if (values.Count == 1)
            {
                expected[values[0]] = expected.GetValueOrDefault(values[0]) + count;
            }
        }

        return changed
            ? figures.FindAll(figure => expected.Any(value => ReplacedFigures.AreTheSameValue(figure, value.Key) && ReplacedFigures.CountIn(after, figure) <= value.Value)
                && (ReplacedFigures.CountIn(before, figure) == 0 || replaced.Exists(old => ReplacedFigures.AreTheSameValue(figure, old))))
            : [];
    }

    /// <summary>Every number a change of a workbook cell replaced that needs no context, once: as shown, which is how a place is named by it, then as stored.</summary>
    private static List<string> BareReplaced(IReadOnlyList<TextChange> changes)
    {
        return [.. changes
            .OrderBy(static change => change.IsCellValue)
            .SelectMany(static change => change.IsCellValue
                ? new[] { ReplacedFigures.BareReplaced(change.OldContent, change.NewContent) }.OfType<string>()
                : change.IsCellShown ? ShownFigure(change, CellFigureStrength.Distinctive) : [])
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Every short figure a workbook cell showed before its change, with the label of its row.</summary>
    private static List<ShortFigure> ShortReplaced(IReadOnlyList<TextChange> changes)
    {
        return [.. changes
            .Where(static change => change.IsCellShown)
            .SelectMany(static change => ShownFigure(change, CellFigureStrength.NeedsContext).Select(figure => new ShortFigure(figure, ReplacedFigures.NumbersIn(figure).First(), change.Label, change.IsOneOfMany)))
            .Distinct()];
    }

    private static IEnumerable<string> ShownFigure(TextChange change, CellFigureStrength strength)
    {
        return ReplacedFigures.ShownReplaced(change.OldContent, change.NewContent, change.IsOneOfMany ? ReplacedFigures.MIN_BARE_SIGNIFICANT_DIGITS : MIN_DRESSED_DIGITS) is { } shown && shown.Strength == strength ? [shown.Figure] : [];
    }

    private sealed record ShortFigure(string Figure, string Digits, string? Label, bool IsOneOfMany);

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex TagRegex();
}

/// <summary>A paragraph or table of a report, named as the analyst sees it, with the texts the check reads: a paragraph's one text or a table's cells.</summary>
public sealed record ReportTextPlace(string ParagraphId, string Place, bool IsTable, IReadOnlyList<string> Texts)
{
    /// <summary>For a text cell of a workbook whose new file is read, the cell's text before the draft changed it; null when it did not.</summary>
    public string? OldText { get; init; }
}

/// <summary>
/// A paragraph's text before and after a change, or, when <see cref="IsCellValue"/>, the value a
/// workbook cell stored before and after, which states a bare number with no unit.
/// </summary>
public sealed record TextChange(string ParagraphId, string? OldContent, string NewContent)
{
    public bool IsCellValue { get; init; }

    /// <summary>True when the contents are what a workbook cell shows in its number format before and after, such as 4,908,592 for a stored 4908591.9.</summary>
    public bool IsCellShown { get; init; }

    /// <summary>True for a shown value past the first ones of a change that moved very many: one of them equals an unrelated "18%" by chance, so a figure under three significant digits needs its context.</summary>
    public bool IsOneOfMany { get; init; }

    /// <summary>For a workbook cell, the label of its row; null when it has none.</summary>
    public string? Label { get; init; }

    /// <summary>For a workbook cell, its address, such as Summary!B2.</summary>
    public string? Cell { get; init; }

    /// <summary>For a workbook cell, the document id of its workbook.</summary>
    public string? WorkbookId { get; init; }
}

/// <summary>A place that still states <see cref="Figure"/>, a figure a change replaced. A place that states several has one entry for each.</summary>
public sealed record StaleFigure(string ParagraphId, string Place, bool IsTable, string Figure)
{
    /// <summary>The figure in the form the place writes it (<see cref="ReplacedFigures.WrittenIn"/>), for the analyst to read.</summary>
    public string? WrittenAs { get; init; }
}

/// <summary>What replaced the figures: a set of Inia's, a restore from History, or the Undo of a set.</summary>
public enum StaleFigureCause
{
    Set,
    Restore,
    Undo,
}
