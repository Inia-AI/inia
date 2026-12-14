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
/// that is a bare number counts when its number is the figure's. It sees quoted figures only: a
/// claim such as "well above the minimum" is outside it. It runs no model.
/// </summary>
public static partial class StaleFigures
{
    private const string PLACE_SEPARATOR = " · ";
    private const string TABLE = "the table";
    private const string TABLE_IN = "the table in {0}";
    private const string NTH_PARAGRAPH = "{0} (paragraph {1})";
    private const string NTH_TABLE = "{0} (table {1})";
    private const string AND = " and ";
    private const string OR = " or ";
    private const string LIST_SEPARATOR = ", ";
    private const string ONE_MORE = "1 more place";
    private const string MORE = "{0} more places";
    private const string ANOTHER_FIGURE = "another figure";
    private const int NAMED_PLACES = 3;
    private const int NAMED_FIGURES = 3;

    private const string ONE_PLACE = "{0} still states {1}, which {2}: {3}.";
    private const string PLACES = "{0} still state {1}, which {2}: {3}.";
    private const string SET_CAUSE = "these changes replace";
    private const string RESTORE_CAUSE = "this restore replaced";
    private const string UNDO_CAUSE = "this undo replaced";
    private const string SET_STEP_ONE = "check it, then edit it by hand or ask Inia to update it";
    private const string SET_STEP_PLACES = "check them, then edit them by hand or ask Inia to update them";
    private const string SET_STEP_ONE_PARAGRAPH = "check them, then edit the paragraph by hand or ask Inia to update it";
    private const string SET_STEP_PARAGRAPHS = "check them, then edit the paragraphs by hand or ask Inia to update them";
    private const string RESTORE_STEP_ONE = "check it, and edit it by hand if it should change too";
    private const string RESTORE_STEP_PLACES = "check them, and edit them by hand if they should change too";
    private const string RESTORE_STEP_ONE_PARAGRAPH = "check them, and edit the paragraph by hand if it should change too";
    private const string RESTORE_STEP_PARAGRAPHS = "check them, and edit the paragraphs by hand if they should change too";
    private const string TABLE_STEP_ONE = "check the table";
    private const string TABLE_STEP_PLACES = "check the tables";

    /// <summary>
    /// The places of <paramref name="report"/> that still state a figure one of <paramref name="changes"/>
    /// replaced, in report order, each with the first such figure it states.
    /// </summary>
    public static List<StaleFigure> Find(IReadOnlyList<ReportTextPlace> report, IReadOnlyList<TextChange> changes)
    {
        List<string> replaced = Replaced(changes);
        if (replaced.Count == 0)
        {
            return [];
        }

        Dictionary<string, string> changed = changes
            .GroupBy(static change => change.ParagraphId, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.Last().NewContent, StringComparer.Ordinal);
        Dictionary<(bool IsTable, string Place), int> named = report
            .GroupBy(static place => (place.IsTable, place.Place))
            .ToDictionary(static group => group.Key, static group => group.Count());
        var seen = new Dictionary<(bool IsTable, string Place), int>();
        var found = new List<StaleFigure>();
        foreach (ReportTextPlace place in report)
        {
            (bool IsTable, string Place) key = (place.IsTable, place.Place);
            int position = seen[key] = seen.GetValueOrDefault(key) + 1;
            string? figure = place.IsTable
                ? place.Texts.Select(cell => ReplacedFigures.FirstStatedInCell(cell, replaced)).FirstOrDefault(static stated => stated is not null)
                : ReplacedFigures.FirstStatedIn(changed.TryGetValue(place.ParagraphId, out string? newContent) ? Text(newContent) : string.Join(' ', place.Texts), replaced);
            if (figure is not null)
            {
                string name = named[key] == 1
                    ? place.Place
                    : string.Format(CultureInfo.InvariantCulture, place.IsTable ? NTH_TABLE : NTH_PARAGRAPH, place.Place, position);
                found.Add(new StaleFigure(place.ParagraphId, name, place.IsTable, figure));
            }
        }

        return found;
    }

    /// <summary>True when one of <paramref name="changes"/> replaces a figure, so the report is worth reading.</summary>
    public static bool ReplaceAFigure(IReadOnlyList<TextChange> changes)
    {
        return Replaced(changes).Count > 0;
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

    /// <summary>
    /// The one sentence the analyst reads when a place still states a replaced figure: the place, or
    /// up to three of them, the figure or figures they state, and the next step; null when there is none.
    /// </summary>
    public static string? Notice(IReadOnlyList<StaleFigure> stale, StaleFigureCause cause)
    {
        if (stale.Count == 0)
        {
            return null;
        }

        string why = cause switch
        {
            StaleFigureCause.Set => SET_CAUSE,
            StaleFigureCause.Restore => RESTORE_CAUSE,
            _ => UNDO_CAUSE,
        };
        string step = Step(cause, stale);
        if (stale.Count == 1)
        {
            return Capitalised(string.Format(CultureInfo.InvariantCulture, ONE_PLACE, stale[0].Place, stale[0].Figure, why, step));
        }

        List<string> places = [.. stale.Take(NAMED_PLACES).Select(static found => found.Place)];
        if (stale.Count > NAMED_PLACES)
        {
            int more = stale.Count - NAMED_PLACES;
            places.Add(more == 1 ? ONE_MORE : string.Format(CultureInfo.InvariantCulture, MORE, more));
        }

        List<string> figures = [.. stale.Select(static found => found.Figure).Distinct(StringComparer.Ordinal)];
        if (figures.Count > NAMED_FIGURES)
        {
            figures = [.. figures.Take(NAMED_FIGURES), ANOTHER_FIGURE];
        }

        return Capitalised(string.Format(CultureInfo.InvariantCulture, PLACES, Listed(places, AND), Listed(figures, OR), why, step));
    }

    /// <summary>
    /// What the analyst does next: check each place, and edit a paragraph by hand or ask Inia to
    /// update it. A table is only to be checked, since Inia cannot change a table.
    /// </summary>
    private static string Step(StaleFigureCause cause, IReadOnlyList<StaleFigure> stale)
    {
        int tables = stale.Count(static found => found.IsTable);
        int paragraphs = stale.Count - tables;
        bool set = cause == StaleFigureCause.Set;
        return (paragraphs, tables) switch
        {
            (0, 1) => TABLE_STEP_ONE,
            (0, _) => TABLE_STEP_PLACES,
            (1, 0) => set ? SET_STEP_ONE : RESTORE_STEP_ONE,
            (_, 0) => set ? SET_STEP_PLACES : RESTORE_STEP_PLACES,
            (1, _) => set ? SET_STEP_ONE_PARAGRAPH : RESTORE_STEP_ONE_PARAGRAPH,
            _ => set ? SET_STEP_PARAGRAPHS : RESTORE_STEP_PARAGRAPHS,
        };
    }

    private static string Listed(List<string> items, string last)
    {
        return items.Count == 1 ? items[0] : string.Join(LIST_SEPARATOR, items[..^1]) + last + items[^1];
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

    private static string Capitalised(string sentence)
    {
        return char.ToUpperInvariant(sentence[0]) + sentence[1..];
    }

    /// <summary>Every figure a change replaced, once, in the order of the changes.</summary>
    private static List<string> Replaced(IReadOnlyList<TextChange> changes)
    {
        return [.. changes
            .SelectMany(static change => ReplacedFigures.Between(Text(change.OldContent), Text(change.NewContent)))
            .Distinct(StringComparer.Ordinal)];
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex TagRegex();
}

/// <summary>A paragraph or table of a report, named as the analyst sees it, with the texts the check reads: a paragraph's one text or a table's cells.</summary>
public sealed record ReportTextPlace(string ParagraphId, string Place, bool IsTable, IReadOnlyList<string> Texts);

/// <summary>A paragraph's text before and after a change.</summary>
public sealed record TextChange(string ParagraphId, string? OldContent, string NewContent);

/// <summary>A place that still states <see cref="Figure"/>, a figure a change replaced.</summary>
public sealed record StaleFigure(string ParagraphId, string Place, bool IsTable, string Figure);

/// <summary>What replaced the figures: a set of Inia's, a restore from History, or the Undo of a set.</summary>
public enum StaleFigureCause
{
    Set,
    Restore,
    Undo,
}
