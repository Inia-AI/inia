using System.Globalization;
using IniaAi.Core.Workflows.Annotations;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// What the analyst reads when places still show a figure that changes replaced: how many places, the
/// old figure or one of them as the example, what to do next, and up to three places by name.
/// </summary>
public static class OldFigureNotice
{
    private const int NAMED_PLACES = 3;
    private const string LIST_SEPARATOR = ", ";
    private const string CHECK_ONE = "Please check it";
    private const string CHECK_MANY = "Please check";
    private const string NO_HEADING = "a paragraph without a heading";

    /// <summary>
    /// The places Inia did not deal with: those of the report, then the cells of other workbooks. Null
    /// when there are none. Inia is offered only where a message can change the place: never for a table.
    /// </summary>
    /// <param name="stale">The places of the report.</param>
    /// <param name="cause">What replaced the figures. After a restore or an Undo the analyst checks the places, since Inia had no part in it.</param>
    /// <param name="cells">The cells of the run's other workbooks.</param>
    /// <param name="iniaMayEditWorkbooks">True when a message may propose a workbook change.</param>
    public static string? ForUnanswered(IReadOnlyList<StaleFigure> stale, StaleFigureCause cause, IReadOnlyList<StaleWorkbookCell>? cells = null, bool iniaMayEditWorkbooks = false)
    {
        bool isSet = cause == StaleFigureCause.Set;
        List<Mention> mentions = [.. Of(stale, isSet), .. (cells ?? []).Select(cell => new Mention(
            (cell.WorkbookId ?? cell.Workbook, cell.Cell),
            $"{cell.Workbook}, {cell.Cell}",
            PlaceKind.Cell,
            cell.Figure,
            cell.WrittenAs,
            isSet && iniaMayEditWorkbooks))];
        if (mentions.Count == 0)
        {
            return null;
        }

        List<Mention> places = [.. mentions.DistinctBy(static mention => mention.Key)];
        bool one = places.Count == 1;
        string next = (places.Exists(static place => place.IniaMayChange), places.TrueForAll(static place => place.IniaMayChange)) switch
        {
            (_, true) => one ? "Ask Inia to update it, or check it yourself" : "Ask Inia to update them, or check them yourself",
            (true, false) => "Please check, or ask Inia to update the text",
            _ => one ? CHECK_ONE : CHECK_MANY,
        };
        return Sentences(places, Figures(mentions, cause), next);
    }

    /// <summary>
    /// The places Inia left on purpose, because it read a long number there as another figure; null when
    /// there are none. Such a number is rarely there by chance, so the analyst is told, while a short
    /// figure Inia kept is not named.
    /// </summary>
    public static string? ForKept(IReadOnlyList<StaleFigure> kept)
    {
        List<Mention> mentions = [.. Of(kept.Where(static found => ReplacedFigures.IsDistinctiveNumber(found.Figure)), iniaMayChange: false)];
        if (mentions.Count == 0)
        {
            return null;
        }

        List<Mention> places = [.. mentions.DistinctBy(static mention => mention.Key)];
        return Sentences(
            places,
            Figures(mentions, StaleFigureCause.Set),
            places.Count == 1 ? $"Inia left it on purpose. {CHECK_ONE}" : $"Inia left them on purpose. {CHECK_MANY}");
    }

    /// <summary>The workbooks that could not be searched for old figures; null when every one was.</summary>
    /// <param name="unread">The name of each workbook that could not be read.</param>
    /// <param name="wereListed">False when the run's workbooks could not be listed.</param>
    public static string? ForUnread(IReadOnlyList<string> unread, bool wereListed)
    {
        if (!wereListed)
        {
            return "The run's other workbooks could not be read, so they may still show old figures. Please open them and check.";
        }

        return unread.Count switch
        {
            0 => null,
            1 => $"{unread[0]} could not be read, so it may still show old figures. Please open it and check.",
            _ => $"{Named(unread)} could not be read, so they may still show old figures. Please open them and check.",
        };
    }

    private static IEnumerable<Mention> Of(IEnumerable<StaleFigure> stale, bool iniaMayChange)
    {
        return stale.OrderBy(static found => found.IsTable).Select(found => new Mention(
            (string.Empty, found.ParagraphId),
            found.Place.Length == 0 ? NO_HEADING : found.Place,
            found.IsTable ? PlaceKind.Table : PlaceKind.Paragraph,
            found.Figure,
            found.WrittenAs,
            iniaMayChange && !found.IsTable));
    }

    private static string Sentences(List<Mention> places, string figures, string next)
    {
        if (places is [{ } only])
        {
            // A file is named as it is written.
            string name = only.Kind == PlaceKind.Cell ? only.Name : char.ToUpperInvariant(only.Name[0]) + only.Name[1..];
            return $"{name} still shows {figures}. {next}.";
        }

        string kind = places.TrueForAll(static place => place.Kind == PlaceKind.Paragraph) ? "sections" : "places";
        return string.Create(CultureInfo.InvariantCulture, $"{places.Count:N0} {kind} still show {figures}. {next}: {Named([.. places.Select(static place => place.Name)])}.");
    }

    /// <summary>The first few names, then a count of the rest.</summary>
    private static string Named(IReadOnlyList<string> names)
    {
        string named = string.Join(LIST_SEPARATOR, names.Take(NAMED_PLACES));
        return names.Count <= NAMED_PLACES ? named : string.Create(CultureInfo.InvariantCulture, $"{named} and {names.Count - NAMED_PLACES:N0} more");
    }

    /// <summary>
    /// The old figure, or one of several as the example, in the form a place writes it. Cells show one
    /// number as 12,345, 12,345.0 and 12,345.00, which is still one figure.
    /// </summary>
    private static string Figures(List<Mention> mentions, StaleFigureCause cause)
    {
        if (mentions.Find(static mention => mention.Figure is not null)?.Figure is not { } first)
        {
            return "the old text of a changed paragraph";
        }

        ILookup<bool, Mention> isFirst = mentions.ToLookup(mention => mention.Figure is { } figure && ReplacedFigures.ReadAsOneValue(first, figure));
        string example = isFirst[true].Select(static mention => mention.WrittenAs).FirstOrDefault(static written => written is not null)
            ?? isFirst[true].Select(static mention => ReplacedFigures.Readable(mention.Figure!)).MinBy(static form => form.Length)!;
        bool one = !isFirst[false].Any();
        string? before = cause switch
        {
            StaleFigureCause.Restore => "from before this restore",
            StaleFigureCause.Undo => "from before this undo",
            _ => null,
        };
        if (before is not null)
        {
            return one ? $"{example}, the figure {before}" : $"figures {before}, such as {example}";
        }

        string several = mentions.Exists(static mention => mention.Figure is null) ? "old figures and text" : "old figures";
        return one ? $"the old figure {example}" : $"{several}, such as {example}";
    }

    private enum PlaceKind
    {
        Paragraph,
        Table,
        Cell,
    }

    /// <param name="Figure">The figure the place still shows; null when it holds the whole old text of a changed paragraph.</param>
    /// <param name="WrittenAs">The figure as the place writes it, when that is known.</param>
    private sealed record Mention((string Workbook, string Place) Key, string Name, PlaceKind Kind, string? Figure, string? WrittenAs, bool IniaMayChange);
}
