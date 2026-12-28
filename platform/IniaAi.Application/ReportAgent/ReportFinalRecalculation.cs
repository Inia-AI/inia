using System.Globalization;
using System.Text.RegularExpressions;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.FileFormats.Excel.CellCheck;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Reads the runtime's final recalculation of a workbook file that passed the cell check. A new
/// error and a result Inia's file stores but the recalculation does not give are findings; a cell
/// the engine cannot calculate is a warning for Inia and a kept cell for the analyst; the moved
/// results, those a date feeds included, are listed as the cells show them; a moved outcome cell,
/// an outcome cell the recalculation could not confirm, and a moved cell no changed cell feeds, are
/// headline lines Accept must confirm; every other result it could not confirm is counted in one
/// sentence for the analyst. A recalculation that did not run is a
/// headline line too, never an empty list. Inia's bytes are never replaced.
/// </summary>
internal static partial class ReportFinalRecalculation
{
    private const string WARNING = "warning, the file still passes: ";
    private const string ITEM_SEPARATOR = "; ";
    private const string MORE = "; and {0} more";
    private const string TRUE_TEXT = "TRUE";
    private const string FALSE_TEXT = "FALSE";
    private const string ROUND_TRIP = "R";
    private const string EMPTY = "empty";
    private const string NOTHING = "nothing";
    private const string QUOTE = "'";
    private const string DOUBLED_QUOTE = "''";
    private const int MAX_LISTED = 10;
    private const int MAX_HEADLINE_CELLS = 3;
    private const double TOLERANCE = 1e-9;

    // Excel and the engine may stop an iteration such as IRR at a slightly different last digit.
    private const double REPRODUCED_TOLERANCE = 1e-6;

    private static readonly HashSet<string> _undecidableFunctions = new(StringComparer.OrdinalIgnoreCase) { "INDIRECT", "OFFSET", "INDEX", "CHOOSE" };
    private static readonly HashSet<string> _literalWords = new(StringComparer.OrdinalIgnoreCase) { "TRUE", "FALSE" };

    /// <summary>What the final recalculation means for one file.</summary>
    public static FinalReading Read(
        string named,
        string workbookName,
        WorkbookRecalculation recalculation,
        WorkbookFacts? facts,
        WorkbookCellCheckResult cells,
        string request)
    {
        if (!recalculation.Recalculated)
        {
            return new FinalReading([], [], [], ShownFromFile(cells, [], facts), [], [Unavailable(workbookName), .. Outcomes(workbookName, recalculation, [], cells, facts, request)])
            {
                UnavailableReason = recalculation.UnavailableReason,
            };
        }

        bool isDate1904 = facts?.IsDate1904 ?? false;
        HashSet<string> listed = [.. cells.Cells.Select(static cell => cell.Cell)];
        Dictionary<string, string?> originals = Originals(cells);
        List<Moved> moved = [.. recalculation.Changes.Select(change => (Change: change, MayDrift: change.Clock == RecalculationClocks.TIME))
            .Concat(recalculation.VolatileChanges.Select(static change => (Change: change, MayDrift: change.Clock != RecalculationClocks.DATE)))
            .Select(entry => new Moved(
                Name(entry.Change.Cell),
                entry.Change,
                From(entry.Change, originals, facts),
                Shown(entry.Change.After, entry.Change.Format, isDate1904),
                entry.MayDrift))];
        recalculation = WithDrifted(recalculation, moved, isDate1904);

        List<string> findings = [];
        findings.AddRange(recalculation.NewErrors.Take(MAX_LISTED).Select(error => string.Format(
            CultureInfo.InvariantCulture,
            "{0}: after the final recalculation {1} gives {2}, which the original does not. Fix the edit so the cell calculates, and save the file there again.",
            named,
            WorkbookFacts.CellName(error.Cell) ?? error.Cell,
            error.Value)));
        if (Differs(named, moved, cells, recalculation, isDate1904) is { } differs)
        {
            findings.Add(differs);
        }

        List<string> warnings = [];
        List<ReportKeptCell> kept = [.. recalculation.Uncalculated.Select(cell => new ReportKeptCell(
            WorkbookFacts.CellName(cell.Cell) ?? cell.Cell,
            Shown(cell.Value, cell.Format, isDate1904) ?? string.Empty,
            cell.Calculated))];
        if (kept.Count > 0)
        {
            warnings.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0} ({1}the final recalculation cannot calculate {2}, so each keeps the result it stores and the analyst sees it marked.)",
                named,
                WARNING,
                Listed(kept.Select(static cell => $"{cell.Cell} ({cell.Value})"), recalculation.UncalculatedCount)));
        }

        if (recalculation.UnconfirmedCount > 0)
        {
            warnings.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0} ({1}the final recalculation could not confirm {2}, so state none of these figures as recalculated. The analyst is told to check them in Excel.)",
                named,
                WARNING,
                Listed(recalculation.Unconfirmed.Select(static entry => Name(entry.Cells)), recalculation.Unconfirmed.Count)));
        }

        List<Moved> unlisted = [.. moved.Where(entry => !listed.Contains(entry.Cell))];
        if (unlisted.Count > 0)
        {
            warnings.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0} ({1}after the final recalculation these results moved: {2}. Check every paragraph that quotes them.)",
                named,
                WARNING,
                Listed(unlisted.Select(static entry => $"{entry.Cell} from {entry.OldShown ?? EMPTY} to {entry.NewShown ?? EMPTY}"), recalculation.ChangedCount + recalculation.VolatileChangedCount - (moved.Count - unlisted.Count))));
        }

        List<MovedResult> results = [.. unlisted.Select(entry => new MovedResult(entry.Cell, entry.Change.Formula ?? string.Empty, StoredBefore(entry.Change, originals), Stored(entry.Change.After)))];
        List<ReportShownValue> shown = [.. moved.Select(static entry => new ReportShownValue(entry.Cell, entry.OldShown, entry.NewShown) { IsDate = WorkbookFacts.IsDate(entry.Change.Format) })];
        shown.InsertRange(0, ShownFromFile(cells with { MovedResults = [] }, [.. shown.Select(static value => value.Cell)], facts));
        List<string> headline = Headline(workbookName, recalculation, moved, cells, facts, request);
        return new FinalReading(findings, warnings, results, shown, kept, headline)
        {
            MovedResultCount = recalculation.ChangedCount + recalculation.VolatileChangedCount - (moved.Count - unlisted.Count),
            UnconfirmedNotice = UnconfirmedNotice(workbookName, recalculation, facts),
        };
    }

    /// <summary>
    /// The moved results among <paramref name="cells"/>, which an analyst reads first, in the order
    /// given: from everything the recalculation reported, the watched cells included, or from the
    /// results Inia's file stores while it did not run. A cell Inia changed is not one of them, nor is one
    /// that shows only a symbol before and after, such as a trend arrow.
    /// </summary>
    public static IReadOnlyList<ReportKeyResult> KeyResults(WorkbookRecalculation recalculation, WorkbookFacts facts, WorkbookCellCheckResult check, IReadOnlyList<string> cells)
    {
        HashSet<string> edited = [.. check.Cells.Select(static cell => cell.Cell)];
        Dictionary<string, string> outcomes = facts.OutcomeCells
            .GroupBy(static outcome => outcome.Cell, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => group.First().Label, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, ReportKeyResult> moved = new(StringComparer.OrdinalIgnoreCase);
        if (recalculation.Recalculated)
        {
            Dictionary<string, string?> originals = Originals(check);
            foreach (RecalculatedChange change in recalculation.Changes.Concat(recalculation.VolatileChanges).Concat(recalculation.Watched.Where(MovedByTheEdit)))
            {
                string cell = Name(change.Cell);
                moved[cell] = new ReportKeyResult(
                    cell,
                    StoredBefore(change, originals),
                    Stored(change.After),
                    From(change, originals, facts),
                    Shown(change.After, change.Format, facts.IsDate1904),
                    outcomes.GetValueOrDefault(cell));
            }
        }
        else
        {
            foreach (MovedResult result in check.MovedResults)
            {
                moved[result.Cell] = new ReportKeyResult(
                    result.Cell,
                    result.OldValue,
                    result.NewValue,
                    facts.ShownIn(result.Cell, result.OldValue),
                    facts.ShownIn(result.Cell, result.NewValue),
                    outcomes.GetValueOrDefault(result.Cell));
            }
        }

        return [.. cells.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(cell => !edited.Contains(cell))
            .Select(cell => moved.GetValueOrDefault(cell))
            .OfType<ReportKeyResult>()
            .Where(static result => !ShowsOnlySymbols(result))];
    }

    /// <summary>A figure that turns into a dash, or a dash into a figure, is not one: only every value shown being a symbol makes it one.</summary>
    private static bool ShowsOnlySymbols(ReportKeyResult result)
    {
        string[] shown = [.. new[] { result.OldShown, result.NewShown }.OfType<string>().Where(static value => !string.IsNullOrWhiteSpace(value))];
        return shown.Length > 0 && shown.All(WorkbookFacts.IsSymbol);
    }

    /// <summary>
    /// The numbers the edit changed, and the results Inia's file stores as moved, as their cells show
    /// them, without the cells in <paramref name="listed"/>. The recalculation lists formula results
    /// only, so a typed input, such as a growth rate, is shown from the file.
    /// </summary>
    private static List<ReportShownValue> ShownFromFile(WorkbookCellCheckResult cells, HashSet<string> listed, WorkbookFacts? facts)
    {
        return facts is null
            ? []
            : [.. cells.Cells.Select(static cell => (cell.Cell, cell.OldValue, cell.NewValue))
                .Concat(cells.MovedResults.Take(ReportWorkbookCheck.MAX_MOVED_RESULTS).Select(static moved => (moved.Cell, moved.OldValue, moved.NewValue)))
                .Where(cell => !listed.Contains(cell.Cell) && double.TryParse(cell.OldValue, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                .Select(cell => new ReportShownValue(cell.Cell, facts.ShownIn(cell.Cell, cell.OldValue), facts.ShownIn(cell.Cell, cell.NewValue)) { IsDate = WorkbookFacts.IsDate(facts.FormatOf(cell.Cell)) })];
    }

    /// <summary>The value as text, as the cell check writes a stored value: a number to its last digit, a text, TRUE or FALSE, an error; null when empty.</summary>
    public static string? Stored(RecalculatedValue value)
    {
        return value switch
        {
            { Number: { } number } => number.ToString(ROUND_TRIP, CultureInfo.InvariantCulture),
            { Text: { } text } => text,
            { Boolean: { } boolean } => boolean ? TRUE_TEXT : FALSE_TEXT,
            { Error: { } error } => error,
            _ => null,
        };
    }

    /// <summary>The value as a cell in <paramref name="format"/> shows it, such as 18.4% for 0.18394; null when empty.</summary>
    public static string? Shown(RecalculatedValue value, string format, bool isDate1904)
    {
        return value.Number is { } number ? WorkbookFacts.Shown(number, format, isDate1904) : Stored(value);
    }

    private static string Unavailable(string workbookName)
    {
        return $"The workbook {workbookName} could not be recalculated after Inia stopped, so the moved results listed are the ones Inia's file stores. Open the file and check its figures before you accept.";
    }

    /// <summary>
    /// The sentence for the analyst when the file stores results the recalculation could not calculate
    /// or confirm; null when there are none. An outcome cell among them has its own headline line.
    /// </summary>
    private static string? UnconfirmedNotice(string workbookName, WorkbookRecalculation recalculation, WorkbookFacts? facts)
    {
        HashSet<string> outcomes = new((facts?.OutcomeCells ?? []).Select(static outcome => outcome.Cell), StringComparer.OrdinalIgnoreCase);
        List<UnconfirmedCells> all = [.. recalculation.Uncalculated.Select(static cell => new UnconfirmedCells(Name(cell.Cell), 1)),
            .. recalculation.Unconfirmed.Select(static entry => entry with { Cells = Name(entry.Cells) })];
        List<UnconfirmedCells> others = [.. all.Where(entry => !outcomes.Contains(entry.Cells))];
        int count = recalculation.UncalculatedCount + recalculation.UnconfirmedCount - (all.Count - others.Count);
        if (count <= 0)
        {
            return null;
        }

        List<UnconfirmedCells> named = [.. others.Take(MAX_HEADLINE_CELLS)];
        int more = count - named.Sum(static entry => entry.Count);
        return string.Format(
            CultureInfo.InvariantCulture,
            count == 1
                ? "Open {0} in Excel to recalculate 1 figure that could not be confirmed and may be out of date: {2}{3}."
                : "Open {0} in Excel to recalculate {1:N0} figures that could not be confirmed and may be out of date: {2}{3}.",
            workbookName,
            count,
            string.Join(", ", named.Select(static entry => entry.Cells)),
            more > 0 ? string.Format(CultureInfo.InvariantCulture, " and {0:N0} more", more) : string.Empty);
    }

    /// <summary>
    /// One finding when Inia's file stores a result the recalculation does not give: a moved cell
    /// whose stored value is not its recalculated one, or a result Inia's file moved that the
    /// recalculation does not move. The second is read only when the runtime listed every move, and
    /// skips a cell the original stored nothing in, which every write-back fills. A result the time of
    /// day feeds is a finding only when Inia's file left it as it was, because no later recalculation
    /// gives it again: <see cref="WithDrifted"/> marks it for the analyst instead. An outcome cell that
    /// the engine gives another result for in the original too is not Inia's to fix:
    /// <see cref="Outcomes"/> names it.
    /// </summary>
    private static string? Differs(string named, List<Moved> moved, WorkbookCellCheckResult cells, WorkbookRecalculation recalculation, bool isDate1904)
    {
        HashSet<string> written = [.. cells.MovedResults.Select(static result => result.Cell), .. cells.Cells.Select(static cell => cell.Cell)];
        List<string> places = [.. moved
            .Where(entry => !Same(entry.Change.Stored, entry.Change.After)
                && (!entry.MayDrift || entry.Change.Stored == RecalculatedValue.Empty || !written.Contains(entry.Cell)))
            .Select(entry => $"{entry.Cell} stores {Shown(entry.Change.Stored, entry.Change.Format, isDate1904) ?? NOTHING} but calculates to {entry.NewShown ?? NOTHING}")];
        HashSet<string> listed = [.. moved.Select(static entry => entry.Cell)];
        places.AddRange(recalculation.Watched
            .Where(watched => !MayDrift(watched)
                && !Same(watched.Stored, watched.After)
                && (MovedByTheEdit(watched) || (!watched.Volatile && written.Contains(Name(watched.Cell))))
                && listed.Add(Name(watched.Cell)))
            .Select(watched => $"{Name(watched.Cell)} stores {Shown(watched.Stored, watched.Format, isDate1904) ?? NOTHING} but calculates to {Shown(watched.After, watched.Format, isDate1904) ?? NOTHING}"));
        if (!recalculation.ChangesCut && recalculation.VolatileCount <= recalculation.Volatile.Count)
        {
            HashSet<string> volatileCells = [.. recalculation.Volatile.Select(Name)];
            places.AddRange(cells.MovedResults
                .Where(result => result.OldValue is not null && !listed.Contains(result.Cell) && !volatileCells.Contains(result.Cell))
                .Select(static result => $"{result.Cell} stores {result.NewValue ?? NOTHING} but calculates to {result.OldValue ?? NOTHING}, as before"));
        }

        if (places.Count == 0)
        {
            return null;
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}: your file stores results the final recalculation does not give: {1}. Run xlsx-recalc with --write-back on your copy, or fix the edit, and save the file there again.",
            named,
            Listed(places, places.Count));
    }

    /// <summary>
    /// The recalculation with each moved result the time of day feeds added to those it could not
    /// confirm, when Inia's file shows another value for it: the time since Inia saved the file may
    /// explain the difference, and so may a result left from an earlier edit.
    /// </summary>
    private static WorkbookRecalculation WithDrifted(WorkbookRecalculation recalculation, List<Moved> moved, bool isDate1904)
    {
        HashSet<string> named = [.. recalculation.Unconfirmed.Select(static entry => Name(entry.Cells))];
        List<UnconfirmedCells> drifted = [.. moved.Where(static entry => entry.MayDrift).Select(static entry => entry.Change)
            .Concat(recalculation.Watched.Where(static watched => MayDrift(watched) && MovedByTheEdit(watched)))
            .Where(change => !ShowsTheSame(change, isDate1904) && named.Add(Name(change.Cell)))
            .Select(static change => new UnconfirmedCells(change.Cell, 1))];
        return recalculation with
        {
            Unconfirmed = [.. recalculation.Unconfirmed, .. drifted],
            UnconfirmedCount = recalculation.UnconfirmedCount + drifted.Count,
        };
    }

    /// <summary>True for a watched cell whose result may differ between two calculations a moment apart. A runtime that names no clock leaves that open for every volatile cell.</summary>
    private static bool MayDrift(RecalculatedChange watched)
    {
        return watched.Clock == RecalculationClocks.TIME || (watched.Volatile && watched.Clock is null);
    }

    /// <summary>True when the file stores the recalculated result, or one the cell shows as the same text.</summary>
    private static bool ShowsTheSame(RecalculatedChange change, bool isDate1904)
    {
        return Same(change.Stored, change.After, REPRODUCED_TOLERANCE)
            || string.Equals(Shown(change.Stored, change.Format, isDate1904), Shown(change.After, change.Format, isDate1904), StringComparison.Ordinal);
    }

    /// <summary>What the original stored in each cell whose stored value Inia's file changed.</summary>
    private static Dictionary<string, string?> Originals(WorkbookCellCheckResult cells)
    {
        Dictionary<string, string?> originals = [];
        foreach ((string cell, string? value) in cells.MovedResults.Select(static result => (result.Cell, result.OldValue))
            .Concat(cells.Cells.Select(static cell => (cell.Cell, cell.OldValue))))
        {
            originals[cell] = value;
        }

        return originals;
    }

    /// <summary>
    /// The original's result as the cell shows it. Where the engine cannot calculate the original, that
    /// is the result the original stored, never the engine's error.
    /// </summary>
    private static string? From(RecalculatedChange change, Dictionary<string, string?> originals, WorkbookFacts? facts)
    {
        if (change.Before.Error is null)
        {
            return Shown(change.Before, change.Format, facts?.IsDate1904 ?? false);
        }

        string? stored = StoredBefore(change, originals);
        return facts is null ? stored : facts.ShownIn(Name(change.Cell), stored);
    }

    private static string? StoredBefore(RecalculatedChange change, Dictionary<string, string?> originals)
    {
        return change.Before.Error is null
            ? Stored(change.Before)
            : originals.TryGetValue(Name(change.Cell), out string? original) ? original : Stored(change.Stored);
    }

    private static List<string> Headline(string workbookName, WorkbookRecalculation recalculation, List<Moved> moved, WorkbookCellCheckResult cells, WorkbookFacts? facts, string request)
    {
        List<string> lines = Outcomes(workbookName, recalculation, moved, cells, facts, request);
        if (recalculation.ChangesCut)
        {
            return lines;
        }

        List<Moved> unfed = Unfed(moved, cells);
        if (unfed.Count > 0)
        {
            lines.Add(string.Format(
                CultureInfo.InvariantCulture,
                "In {0}, {1} moved though no cell the change touched feeds {2}.",
                workbookName,
                string.Join(", ", unfed.Take(MAX_HEADLINE_CELLS).Select(static entry => $"{entry.Cell} (from {entry.OldShown ?? EMPTY} to {entry.NewShown ?? EMPTY})"))
                    + (unfed.Count > MAX_HEADLINE_CELLS ? string.Format(CultureInfo.InvariantCulture, MORE, unfed.Count - MAX_HEADLINE_CELLS) : string.Empty),
                unfed.Count == 1 ? "it" : "them"));
        }

        return lines;
    }

    /// <summary>
    /// A line for each outcome cell whose value moves, with its old and new values as the cell shows
    /// them: from the recalculation's watched cells and moved results, from the cells the edit
    /// changed, and, when the recalculation did not run, from the results Inia's file stores. An
    /// outcome cell the recalculation could not confirm is a line of its own: one it could not
    /// calculate, one whose stored value it does not give, or one it did not report because it listed
    /// only part of what moved.
    /// </summary>
    private static List<string> Outcomes(string workbookName, WorkbookRecalculation recalculation, List<Moved> moved, WorkbookCellCheckResult cells, WorkbookFacts? facts, string request)
    {
        List<string> lines = [];
        if (facts is null)
        {
            return lines;
        }

        Dictionary<string, (string? Old, string? New)> values = new(StringComparer.OrdinalIgnoreCase);
        if (!recalculation.Recalculated)
        {
            foreach (MovedResult result in cells.MovedResults)
            {
                values[result.Cell] = (facts.ShownIn(result.Cell, result.OldValue), facts.ShownIn(result.Cell, result.NewValue));
            }
        }

        foreach (ChangedCell cell in cells.Cells)
        {
            values[cell.Cell] = (facts.ShownIn(cell.Cell, cell.OldValue), facts.ShownIn(cell.Cell, cell.NewValue));
        }

        foreach (Moved entry in moved)
        {
            values[entry.Cell] = (entry.OldShown, entry.NewShown);
        }

        Dictionary<string, string?> originals = Originals(cells);
        foreach (RecalculatedChange watched in recalculation.Watched)
        {
            values[Name(watched.Cell)] = MovedByTheEdit(watched)
                ? (From(watched, originals, facts), Shown(watched.After, watched.Format, facts.IsDate1904))
                : (null, null);
        }

        Dictionary<string, string?> unconfirmed = UnconfirmedOutcomes(recalculation, facts);

        foreach (WorkbookOutcomeCell outcome in facts.OutcomeCells)
        {
            bool mentioned = request.Contains(outcome.Label, StringComparison.OrdinalIgnoreCase) || request.Contains(outcome.Cell, StringComparison.OrdinalIgnoreCase);
            bool known = values.TryGetValue(outcome.Cell, out (string? Old, string? New) value);
            if (unconfirmed.TryGetValue(outcome.Cell, out string? stored))
            {
                lines.Add(known && !string.Equals(value.Old, value.New, StringComparison.Ordinal)
                    ? $"{outcome.Label} ({outcome.Cell}) in {workbookName} moves from {value.Old ?? EMPTY} to {value.New ?? EMPTY}, which could not be confirmed. Open the workbook in Excel and check it before you accept."
                    : $"{outcome.Label} ({outcome.Cell}) in {workbookName} could not be confirmed{(stored is null ? string.Empty : $" and still shows {stored}")}. Open the workbook in Excel and check it before you accept.");
                continue;
            }

            if (!known)
            {
                if (recalculation.ChangesCut)
                {
                    lines.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} ({1}) in {2} could not be confirmed: more than {3:N0} results moved, and the recalculation did not report it. Open the workbook and check it before you accept.",
                        outcome.Label,
                        outcome.Cell,
                        workbookName,
                        IAgentWorkbookRecalculator.MAX_LISTED));
                }

                continue;
            }

            if (string.Equals(value.Old, value.New, StringComparison.Ordinal))
            {
                continue;
            }

            string line = $"{outcome.Label} ({outcome.Cell}) moves from {value.Old ?? EMPTY} to {value.New ?? EMPTY} in {workbookName}.";
            lines.Add(mentioned ? line : line + " The request did not mention it.");
        }

        return lines;
    }

    /// <summary>Each outcome cell the recalculation could not confirm, with the value the file stores as the cell shows it; null when that value is not known.</summary>
    private static Dictionary<string, string?> UnconfirmedOutcomes(WorkbookRecalculation recalculation, WorkbookFacts facts)
    {
        Dictionary<string, string?> unconfirmed = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, RecalculatedChange> watched = recalculation.Watched
            .GroupBy(static change => Name(change.Cell), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.OrdinalIgnoreCase);
        List<CellRange> ranges = [.. recalculation.Unconfirmed.Select(static entry => CellRange.Of(entry.Cells)).OfType<CellRange>()];
        foreach (string cell in facts.OutcomeCells.Select(static outcome => outcome.Cell))
        {
            if (recalculation.Uncalculated.FirstOrDefault(entry => string.Equals(Name(entry.Cell), cell, StringComparison.OrdinalIgnoreCase)) is { } uncalculated)
            {
                unconfirmed[cell] = Shown(uncalculated.Value, uncalculated.Format, facts.IsDate1904);
            }
            else if (watched.TryGetValue(cell, out RecalculatedChange? change) && NotReproduced(change, facts.IsDate1904))
            {
                unconfirmed[cell] = Shown(change.Stored, change.Format, facts.IsDate1904);
            }
            else if (CellRef.Of(cell) is { } reference && ranges.Exists(range => range.Holds(reference)))
            {
                unconfirmed[cell] = change is null ? null : Shown(change.Stored, change.Format, facts.IsDate1904);
            }
        }

        return unconfirmed;
    }

    /// <summary>
    /// True when the edit does not move the cell and the engine gives another result than the file
    /// stores. A result a date feeds is compared as the cell shows it, because it may differ by the
    /// time since the file was saved.
    /// </summary>
    private static bool NotReproduced(RecalculatedChange watched, bool isDate1904)
    {
        return !MovedByTheEdit(watched)
            && !(watched.Volatile ? ShowsTheSame(watched, isDate1904) : Same(watched.Stored, watched.After, REPRODUCED_TOLERANCE));
    }

    /// <summary>
    /// The moved cells whose formula, read as text, refers to no cell the change touched, directly or
    /// through another moved cell. A formula the text cannot decide, one that names a defined name or
    /// reaches cells through INDIRECT, OFFSET, INDEX or CHOOSE, counts as fed, and so does every moved
    /// cell that depends on it. A LET or LAMBDA formula is one, because its own names read as defined names.
    /// </summary>
    private static List<Moved> Unfed(List<Moved> moved, WorkbookCellCheckResult cells)
    {
        List<CellRef> fed = [.. cells.Cells.Select(static cell => CellRef.Of(cell.Cell)).OfType<CellRef>()];
        if (fed.Count == 0)
        {
            return [];
        }

        HashSet<string> listed = [.. cells.Cells.Select(static cell => cell.Cell)];
        List<(Moved Entry, string Sheet, List<CellRange>? Ranges)> open = [.. moved
            .Where(entry => !listed.Contains(entry.Cell) && entry.Change.Formula is not null)
            .Select(static entry => (entry, CellRef.Of(entry.Cell)?.Sheet ?? string.Empty, Ranges(entry.Change.Formula!, CellRef.Of(entry.Cell)?.Sheet ?? string.Empty)))];
        fed.AddRange(open.Where(static entry => entry.Ranges is null).Select(static entry => CellRef.Of(entry.Entry.Cell)).OfType<CellRef>());
        open.RemoveAll(static entry => entry.Ranges is null);
        bool grew = true;
        while (grew)
        {
            grew = false;
            for (int index = open.Count - 1; index >= 0; index--)
            {
                if (open[index].Ranges!.Exists(range => fed.Exists(range.Holds)))
                {
                    if (CellRef.Of(open[index].Entry.Cell) is { } cell)
                    {
                        fed.Add(cell);
                    }

                    open.RemoveAt(index);
                    grew = true;
                }
            }
        }

        return [.. open.Select(static entry => entry.Entry)];
    }

    /// <summary>The ranges a formula refers to, each with its sheet; null when the text cannot decide what it refers to.</summary>
    private static List<CellRange>? Ranges(string formula, string ownSheet)
    {
        string withoutStrings = StringLiteralRegex().Replace(formula, string.Empty);
        List<CellRange> ranges = [];
        foreach (Match match in ReferenceRegex().Matches(withoutStrings))
        {
            string sheet = match.Groups["sheet"].Success ? SheetOf(match.Groups["sheet"].Value) : ownSheet;
            CellRef? first = CellRef.Of(sheet, match.Groups["first"].Value);
            CellRef? last = match.Groups["last"].Success ? CellRef.Of(sheet, match.Groups["last"].Value) : first;
            if (first is null || last is null)
            {
                return null;
            }

            ranges.Add(new CellRange(first, last));
        }

        string rest = ReferenceRegex().Replace(withoutStrings, string.Empty);
        foreach (Match word in WordRegex().Matches(rest))
        {
            bool isFunction = word.Groups["call"].Success;
            if ((isFunction && _undecidableFunctions.Contains(word.Groups["word"].Value))
                || (!isFunction && !_literalWords.Contains(word.Groups["word"].Value)))
            {
                return null;
            }
        }

        return ranges;
    }

    private static string SheetOf(string qualifier)
    {
        string sheet = qualifier.TrimEnd('!');
        return sheet.Length > 1 && sheet[0] == '\'' && sheet[^1] == '\'' ? sheet[1..^1].Replace(DOUBLED_QUOTE, QUOTE, StringComparison.Ordinal) : sheet;
    }

    private static string Listed(IEnumerable<string> items, int total)
    {
        List<string> shown = [.. items.Take(MAX_LISTED)];
        string list = string.Join(ITEM_SEPARATOR, shown);
        return total > shown.Count ? list + string.Format(CultureInfo.InvariantCulture, MORE, total - shown.Count) : list;
    }

    /// <summary>False when the engine gives the same result for the original, or gives only an error for both.</summary>
    private static bool MovedByTheEdit(RecalculatedChange watched)
    {
        return !Same(watched.Before, watched.After) && (watched.Before.Error is null || watched.After.Error is null);
    }

    /// <summary>A cell or range as the analyst reads it, its sheet quoted when the name needs it.</summary>
    private static string Name(string runtimeName)
    {
        int colon = runtimeName.LastIndexOf(':');
        return colon > runtimeName.LastIndexOf('!') && WorkbookFacts.CellName(runtimeName[..colon]) is { } first
            ? first + runtimeName[colon..]
            : WorkbookFacts.CellName(runtimeName) ?? runtimeName;
    }

    private static bool Same(RecalculatedValue first, RecalculatedValue second, double tolerance = TOLERANCE)
    {
        if (first.Number is { } one && second.Number is { } two)
        {
            return Math.Abs(one - two) <= tolerance * Math.Max(1, Math.Max(Math.Abs(one), Math.Abs(two)));
        }

        return first == second;
    }

    [GeneratedRegex("\"(?:[^\"]|\"\")*\"")]
    private static partial Regex StringLiteralRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_.'])(?<sheet>(?:'(?:[^']|'')+'|[A-Za-z_][A-Za-z0-9_.]*)!)?(?<first>\$?[A-Za-z]{1,3}\$?\d+)(?::(?<last>\$?[A-Za-z]{1,3}\$?\d+))?(?![A-Za-z0-9_(])")]
    private static partial Regex ReferenceRegex();

    [GeneratedRegex(@"(?<word>[A-Za-z_][A-Za-z0-9_.]*)(?<call>\s*\()?")]
    private static partial Regex WordRegex();

    private sealed record Moved(string Cell, RecalculatedChange Change, string? OldShown, string? NewShown, bool MayDrift);

    private sealed record CellRef(string Sheet, int Column, int Row)
    {
        public static CellRef? Of(string cell)
        {
            int bang = cell.LastIndexOf('!');
            return bang <= 0 ? null : Of(SheetOf(cell[..bang]), cell[(bang + 1)..]);
        }

        public static CellRef? Of(string sheet, string reference)
        {
            Match match = CellRegex().Match(reference);
            if (!match.Success)
            {
                return null;
            }

            int column = 0;
            foreach (char letter in match.Groups["column"].Value.ToUpperInvariant())
            {
                column = (column * 26) + (letter - 'A' + 1);
            }

            return new CellRef(sheet, column, int.Parse(match.Groups["row"].Value, CultureInfo.InvariantCulture));
        }
    }

    private sealed record CellRange(CellRef First, CellRef Last)
    {
        /// <summary>The range the runtime names, <c>Sheet name!A1:B2</c> or one cell; null when it names none.</summary>
        public static CellRange? Of(string name)
        {
            int colon = name.LastIndexOf(':');
            bool isRange = colon > name.LastIndexOf('!');
            CellRef? first = CellRef.Of(isRange ? name[..colon] : name);
            CellRef? last = isRange && first is not null ? CellRef.Of(first.Sheet, name[(colon + 1)..]) : first;
            return first is null || last is null ? null : new CellRange(first, last);
        }

        public bool Holds(CellRef cell)
        {
            return string.Equals(cell.Sheet, First.Sheet, StringComparison.OrdinalIgnoreCase)
                && cell.Column >= Math.Min(First.Column, Last.Column) && cell.Column <= Math.Max(First.Column, Last.Column)
                && cell.Row >= Math.Min(First.Row, Last.Row) && cell.Row <= Math.Max(First.Row, Last.Row);
        }
    }

    [GeneratedRegex(@"^\$?(?<column>[A-Za-z]{1,3})\$?(?<row>\d{1,7})$")]
    private static partial Regex CellRegex();
}

/// <summary>What the final recalculation means for one file; <see cref="UnavailableReason"/> is set when it did not run.</summary>
internal sealed record FinalReading(
    IReadOnlyList<string> Findings,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<MovedResult> MovedResults,
    IReadOnlyList<ReportShownValue> Shown,
    IReadOnlyList<ReportKeptCell> KeptCells,
    IReadOnlyList<string> Headline)
{
    public string? UnavailableReason { get; init; }

    /// <summary>How many results moved besides the cells the edit lists; null when the recalculation did not run.</summary>
    public int? MovedResultCount { get; init; }

    /// <summary>One sentence for the analyst when the file stores figures the recalculation could not confirm; null when there are none.</summary>
    public string? UnconfirmedNotice { get; init; }
}
