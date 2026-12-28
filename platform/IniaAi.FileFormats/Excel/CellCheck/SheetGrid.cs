using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>A filled cell of a sheet. <see cref="Text"/> is set for a text, <see cref="Number"/> for a number; a true or false and an error have neither.</summary>
/// <param name="Stored">What the cell stores, as written.</param>
internal sealed record GridCell(int Column, string? Text, double? Number, string Stored, string Format, bool IsDate1904, bool HasFormula)
{
    /// <summary>The value as the cell shows it.</summary>
    public string Shown => Number is { } number ? WorkbookFacts.Shown(number, Format, IsDate1904) : Stored;

    public bool IsDate => Number is not null && WorkbookFacts.IsDate(Format);
}

/// <summary>What a column's heading is: a period such as a year or a month, a text, or a number that only counts.</summary>
internal enum HeadingKind
{
    Period,
    Text,
    Counter,
}

internal sealed record ColumnHeading(string Text, HeadingKind Kind);

/// <summary>
/// The filled cells of one worksheet by row and column, read to say in the sheet's own words what a
/// cell stands for: the label of its row and the heading of its column. Both are read from where a
/// table usually has them and left out when the sheet does not make them clear, since no name is
/// better than a wrong one.
/// </summary>
internal sealed partial class SheetGrid
{
    private const int MAX_ROWS_ABOVE = 1000;
    private const int MAX_HEADING_ROWS = 4;
    private const int MAX_HEADING_LENGTH = 40;
    private const int MIN_COUNTED = 3;
    private const int MIN_PERIODS = 2;
    private const int MAX_UNIT_LENGTH = 4;
    private const int FIRST_YEAR = 1950;
    private const int LAST_YEAR = 2100;
    private const string NUMBER_TYPE = "n";

    private static readonly HashSet<string?> _textTypes = ["s", "inlineStr", "str"];

    private readonly Dictionary<int, SortedList<int, GridCell>> _rows = [];
    private readonly Dictionary<CellPosition, string> _formats = [];

    /// <summary>What each row says as a row of headings, worked out once: a value asks every row above it, and so does its neighbour.</summary>
    private readonly Dictionary<int, HeadingRow> _headings = [];

    /// <summary>The rows that hold a filled cell, from the top.</summary>
    public IEnumerable<int> Rows => _rows.Keys.Order();

    /// <summary>The sheet read row by row, or null when it cannot be read.</summary>
    /// <param name="formatOf">The number format of a cell.</param>
    public static SheetGrid? Read(CellCheckPackage package, string part, IReadOnlyList<string> sharedStrings, bool isDate1904, Func<XElement, string> formatOf)
    {
        SheetGrid grid = new();
        try
        {
            using SheetStream stream = SheetStream.Open(package, part);
            while (stream.NextRow() is { } row)
            {
                foreach (XElement cell in row.Elements(CellContent.Cell))
                {
                    if (CellContent.Position(cell) is { } position)
                    {
                        grid.Add(position, cell, sharedStrings, isDate1904, formatOf(cell));
                    }
                }
            }
        }
        catch (SheetUnreadableException)
        {
            return null;
        }

        return grid;
    }

    /// <summary>The number format of a cell, filled or not; null when the sheet does not hold the cell.</summary>
    public string? Format(CellPosition cell)
    {
        return _formats.GetValueOrDefault(cell);
    }

    public IEnumerable<GridCell> Row(int row)
    {
        return _rows.TryGetValue(row, out SortedList<int, GridCell>? cells) ? cells.Values : [];
    }

    /// <summary>
    /// The text that names a cell's row: the leftmost text before the cell. When that text is an
    /// internal key, such as <c>is_gross_profit</c>, and a readable text stands between it and the
    /// row's first value, that text is the label.
    /// </summary>
    public GridCell? Label(CellPosition cell)
    {
        List<GridCell> before = [.. Row(cell.Row).TakeWhile(other => other.Column < cell.Column)];
        int first = before.FindIndex(static other => other.Text is not null);
        if (first < 0)
        {
            return null;
        }

        return InternalKey().IsMatch(before[first].Text!)
            ? before.Skip(first + 1).TakeWhile(static other => other.Text is not null).FirstOrDefault(static other => IsReadable(other.Text!)) ?? before[first]
            : before[first];
    }

    /// <summary>
    /// The heading of a cell's column, such as <c>FY2026</c>: the nearest row above the cell whose
    /// cells read as headings, with nothing but headings, a title or an empty cell over it. Null when
    /// no row does, when a period further up says the nearest may be a line of the table instead, and
    /// for a value that stands alone in its row under a table of several columns, as a settings list
    /// below a table has them.
    /// </summary>
    public ColumnHeading? Heading(CellPosition cell)
    {
        return HeadingOver(cell)?.Heading;
    }

    /// <summary>
    /// The filled cells before a cell in its row, nearest first, that stand after the row's label: those
    /// directly before it, or, when an empty column sets the cell apart, those under the periods of the
    /// row that heads its column.
    /// </summary>
    public IEnumerable<GridCell> Before(CellPosition cell)
    {
        int label = Label(cell)?.Column ?? 0;
        if (At(cell.Row, cell.Column - 1) is not null)
        {
            for (int column = cell.Column - 1; column > label && At(cell.Row, column) is { } found; column--)
            {
                yield return found;
            }

            yield break;
        }

        int? headings = HeadingOver(cell)?.Row ?? (HeadingIn(cell.Row, cell.Column) is { Kind: HeadingKind.Period } ? cell.Row : null);
        if (headings is not { } row)
        {
            yield break;
        }

        foreach (GridCell found in Row(cell.Row).Where(other => other.Column > label && other.Column < cell.Column).Reverse())
        {
            if (HeadingIn(row, found.Column) is { Kind: HeadingKind.Period })
            {
                yield return found;
            }
        }
    }

    /// <summary>The heading of a cell's column (<see cref="Heading"/>) with the row it stands in.</summary>
    private (ColumnHeading Heading, int Row)? HeadingOver(CellPosition cell)
    {
        (ColumnHeading Heading, int Row)? found = null;
        int last = Math.Max(1, cell.Row - MAX_ROWS_ABOVE);
        for (int row = cell.Row - 1; row >= last; row--)
        {
            if (HeadingIn(row, cell.Column) is not { } nearest)
            {
                continue;
            }

            if (StandsAlone(cell, Run(row, cell.Column)!))
            {
                return null;
            }

            List<(ColumnHeading Heading, int Row)> block = [(nearest, row)];
            while (block.Count < MAX_HEADING_ROWS && HeadingIn(row - 1, cell.Column) is { } above)
            {
                row--;
                block.Add((above, row));
            }

            if (Run(row - 1, cell.Column) is { } over && !IsTitle(over))
            {
                continue;
            }

            int period = block.FindIndex(static line => line.Heading.Kind == HeadingKind.Period);
            if (period >= 0)
            {
                return found is null ? block[period] : null;
            }

            found ??= block[Math.Max(0, block.FindLastIndex(static line => line.Heading.Kind == HeadingKind.Text))];
        }

        return found;
    }

    private void Add(CellPosition position, XElement cell, IReadOnlyList<string> sharedStrings, bool isDate1904, string format)
    {
        _formats[position] = format;
        string? stored = CellContent.Value(cell, sharedStrings);
        if (string.IsNullOrWhiteSpace(stored))
        {
            return;
        }

        string? type = (string?)cell.Attribute(CellContent.TYPE);
        bool isText = _textTypes.Contains(type);
        double? number = (type is null or NUMBER_TYPE) && double.TryParse(stored, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : null;
        if (!_rows.TryGetValue(position.Row, out SortedList<int, GridCell>? row))
        {
            _rows[position.Row] = row = [];
        }

        row[position.Column] = new GridCell(position.Column, isText ? stored : null, number, stored, format, isDate1904, cell.Element(CellContent.Formula) is not null);
    }

    private GridCell? At(int row, int column)
    {
        return _rows.TryGetValue(row, out SortedList<int, GridCell>? cells) && cells.TryGetValue(column, out GridCell? cell) ? cell : null;
    }

    /// <summary>What the cell in <paramref name="column"/> says as a heading, or null when it is empty or its row holds values and not headings.</summary>
    private ColumnHeading? HeadingIn(int row, int column)
    {
        return Headings(row) is { } headings && headings.Place(column) is { } place ? headings.Texts[place] : null;
    }

    /// <summary>The unbroken run of filled cells of a row that holds <paramref name="column"/>; null when its cell is empty.</summary>
    private List<GridCell>? Run(int row, int column)
    {
        return Headings(row) is { } headings && headings.Place(column) is { } place ? headings.Runs[place] : null;
    }

    private HeadingRow? Headings(int row)
    {
        if (!_headings.TryGetValue(row, out HeadingRow? headings) && _rows.TryGetValue(row, out SortedList<int, GridCell>? cells))
        {
            _headings[row] = headings = HeadingRow.Of(cells);
        }

        return headings;
    }

    /// <summary>What each cell of an unbroken run says as a heading, in its order; all null when the run holds values and not headings.</summary>
    private static ColumnHeading?[] HeadingsOf(List<GridCell> run)
    {
        List<GridCell> counters = [.. run.Where(static cell => cell.Number is not null && !IsPeriod(cell))];
        if (run.Exists(static cell => cell.Text is null && cell.Number is null)
            || (run.Exists(IsWorkedOutText) && run.Count(static cell => cell.Text is not null && IsPeriod(cell)) < MIN_PERIODS)
            || (counters.Count > 0 && !Counts(counters)))
        {
            return new ColumnHeading?[run.Count];
        }

        bool repeats = Repeats(run);
        bool repeatsAfterItsLabel = run[0].Text is null ? repeats : Repeats(run[1..]);
        return [.. run.Select((cell, index) => (index == 0 ? repeats : repeatsAfterItsLabel) ? null : HeadingOf(run, cell))];
    }

    /// <summary>True for a text a formula gives that is no period, such as <c>n.a.</c>: a result, or a heading left open among periods.</summary>
    private static bool IsWorkedOutText(GridCell cell)
    {
        return cell is { Text: not null, HasFormula: true } && !IsPeriod(cell);
    }

    /// <summary>True when several cells all show the same, so none of them tells its column from the next.</summary>
    private static bool Repeats(List<GridCell> cells)
    {
        return cells.Count >= MIN_COUNTED && cells[0].Shown is { } first && cells.TrueForAll(cell => string.Equals(cell.Shown, first, StringComparison.Ordinal));
    }

    private static ColumnHeading? HeadingOf(List<GridCell> run, GridCell own)
    {
        if (IsPeriod(own))
        {
            return new ColumnHeading(own.Shown.Trim(), HeadingKind.Period);
        }

        if (run.Count == 1 || own.Shown.Length > MAX_HEADING_LENGTH || IsWorkedOutText(own))
        {
            return null;
        }

        if (own.Number is not null)
        {
            return new ColumnHeading(run[0].Text is { } unit && PeriodWord().IsMatch(unit) ? $"{unit.Trim()} {own.Shown}" : own.Shown, HeadingKind.Counter);
        }

        if (own.Text!.Any(char.IsLetterOrDigit))
        {
            return new ColumnHeading(own.Text!.Trim(), HeadingKind.Text);
        }

        return run.FindLast(cell => cell.Column < own.Column && cell.Shown.Any(char.IsLetterOrDigit)) is { } named && (named.Column > run[0].Column || IsPeriod(named))
            ? new ColumnHeading($"{named.Shown.Trim()} {own.Text!.Trim()}", IsPeriod(named) ? HeadingKind.Period : HeadingKind.Text)
            : new ColumnHeading(own.Text!.Trim(), HeadingKind.Text);
    }

    /// <summary>True when the cell's row fills no other column of a table that heads several, <paramref name="headings"/> being its row of headings.</summary>
    private bool StandsAlone(CellPosition cell, List<GridCell> headings)
    {
        int label = Label(cell)?.Column ?? 0;
        List<GridCell> columns = [.. headings.Where(heading => heading.Column > label)];
        return columns.Count >= MIN_COUNTED && !columns.Exists(heading => heading.Column != cell.Column && At(cell.Row, heading.Column) is not null);
    }

    /// <summary>True for a text that stands alone in its row, as a table's title does.</summary>
    private static bool IsTitle(List<GridCell> run)
    {
        return run is [{ Text: not null }];
    }

    /// <summary>True for whole numbers that count up by one, as the months of a forecast do.</summary>
    private static bool Counts(List<GridCell> cells)
    {
        return cells.Count >= MIN_COUNTED
            && cells[0].Number is { } first
            && first == Math.Floor(first)
            && !cells.Where((cell, index) => cell.Number != first + index).Any();
    }

    private static bool IsPeriod(GridCell cell)
    {
        return cell switch
        {
            { Text: { } text } => text.Length <= MAX_HEADING_LENGTH && Period().IsMatch(text.Trim()),
            { IsDate: true } => true,
            { Number: { } number } => number is >= FIRST_YEAR and <= LAST_YEAR && number == Math.Floor(number) && cell.Shown.Count(char.IsAsciiDigit) == 4 && !cell.Shown.Contains(',', StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>True for words an analyst can read: not another key, and not a short code such as a currency.</summary>
    private static bool IsReadable(string text)
    {
        string trimmed = text.Trim();
        return trimmed.Any(char.IsLetter)
            && !InternalKey().IsMatch(trimmed)
            && (trimmed.Length > MAX_UNIT_LENGTH || trimmed.Any(char.IsLower));
    }

    /// <summary>A row read as headings: for each filled cell, in column order, the unbroken run that holds it and what it says as a heading.</summary>
    private sealed record HeadingRow(SortedList<int, GridCell> Cells, List<GridCell>[] Runs, ColumnHeading?[] Texts)
    {
        public static HeadingRow Of(SortedList<int, GridCell> cells)
        {
            var row = new HeadingRow(cells, new List<GridCell>[cells.Count], new ColumnHeading?[cells.Count]);
            int start = 0;
            while (start < cells.Count)
            {
                int end = start + 1;
                while (end < cells.Count && cells.Keys[end] == cells.Keys[end - 1] + 1)
                {
                    end++;
                }

                List<GridCell> run = [.. Enumerable.Range(start, end - start).Select(place => cells.Values[place])];
                Array.Fill(row.Runs, run, start, run.Count);
                HeadingsOf(run).CopyTo(row.Texts, start);
                start = end;
            }

            return row;
        }

        public int? Place(int column)
        {
            int place = Cells.IndexOfKey(column);
            return place < 0 ? null : place;
        }
    }

    [GeneratedRegex(@"^\s*[A-Za-z0-9]+(?:[_.][A-Za-z0-9]+)+\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex InternalKey();

    /// <summary>A year; a year, half, quarter, month or week written as a word or a letter with its number; or a month's name, alone or after the word for a year (<c>FY Mar-27</c>), in English, French or Arabic.</summary>
    [GeneratedRegex(
        @"(?<!\d)(?:19|20)\d{2}(?!\d)"
        + @"|^(?:LTM|NTM|TTM|YTD)\b"
        + @"|^(?:FY|CY|YEAR|YR|Y|QUARTER|QTR|Q|HALF|H|MONTH|M|WEEK|W|ANN[EÉ]E|AN|TRIMESTRE|T|SEMESTRE|S|MOIS|السنة|سنة|الربع|الشهر|شهر)[\s'\-]*\d{1,3}(?:[\s'\-AEFB(]|$)"
        + @"|^[1-4]\s?[QHTS][\s'\-]*\d{2}$"
        + @"|^(?:(?:FYE?|CY|YE)[\s'\-]+)?(?:JAN(?:UARY|V|VIER)?|FEB(?:RUARY)?|F[EÉ]V(?:RIER)?|MAR(?:CH|S)?|APR(?:IL)?|AVR(?:IL)?|MA[YI]|JUNE?|JUIN|JULY?|JUIL(?:LET)?|AUG(?:UST)?|AO[UÛ]T|SEPT?(?:EMBER|EMBRE)?|OCT(?:OBER|OBRE)?|NOV(?:EMBER|EMBRE)?|D[EÉ]C(?:EMBER|EMBRE)?)\.?(?:[\s'\-]*\d{2})?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Period();

    [GeneratedRegex(@"^\s*(?:YEAR|MONTH|QUARTER|WEEK|PERIOD|ANN[EÉ]E|MOIS|TRIMESTRE|SEMAINE|P[EÉ]RIODE|السنة|سنة|الشهر|شهر|الفترة)\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PeriodWord();
}
