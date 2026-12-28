using System.Globalization;
using System.Xml.Linq;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>A cell a template marks as an outcome, such as a rating or a limit, by a defined name.</summary>
/// <param name="Label">The name after its prefix, with underscores read as spaces, such as <c>Rating</c> or <c>Tier 2 cap</c>; followed by its sheet, as <c>Rating (Scorecard)</c>, when two outcome cells share a label.</param>
/// <param name="Cell">The cell as the cell check names it, <c>Sheet1!A1</c> or <c>'Sheet name'!A1</c>.</param>
public sealed record WorkbookOutcomeCell(string Label, string Cell);

/// <summary>A cell that stores text, named as the cell check names it, with its text.</summary>
public sealed record WorkbookTextCell(string Cell, string Text);

/// <summary>A cell as it shows its value, named as the cell check names it.</summary>
public sealed record WorkbookShownCell(string Cell, string Shown);

/// <summary>A cell that stores a typed number, no formula's result, named as the cell check names it, with the number as stored.</summary>
public sealed record WorkbookNumberCell(string Cell, string Value);

/// <summary>
/// What the report gate reads from a workbook besides its cells' changes: the date system its
/// values are shown in, the cells its template marks as outcomes, its text cells, and what its
/// sheets call a cell's row and column. A template
/// marks an outcome cell with a defined name that starts <see cref="OUTCOME_NAME_PREFIX"/> and
/// refers to one cell, such as <c>INIA_OUTCOME_Rating</c> for <c>Scorecard!$C$7</c>; Excel's Name
/// Manager makes one. The package is read under the cell check's limits.
/// </summary>
public sealed class WorkbookFacts
{
    public const string OUTCOME_NAME_PREFIX = "INIA_OUTCOME_";

    private const string SHEET_SEPARATOR = "!";
    private const string LABEL_SPACE = "_";
    private const string WORKBOOK_PROPERTIES = "workbookPr";
    private const string DATE_1904_ATTRIBUTE = "date1904";
    private const string CELL_REFERENCE_ATTRIBUTE = "r";
    private const string TYPE_ATTRIBUTE = "t";
    private const string NUMBER_TYPE = "n";
    private const string SHARED_STRING_TYPE = "s";
    private const string INLINE_STRING_TYPE = "inlineStr";
    private const string FORMULA_STRING_TYPE = "str";
    private const string STYLES_PART = "xl/styles.xml";
    private const string STYLE_ATTRIBUTE = "s";
    private const string NUMBER_FORMAT_ID_ATTRIBUTE = "numFmtId";
    private const string FORMAT_CODE_ATTRIBUTE = "formatCode";
    private const string LABEL_WITH_SHEET = "{0} ({1})";
    private const string GENERAL_FORMAT_ID = "0";
    private const string NAME_ATTRIBUTE = "name";
    private const string STATE_ATTRIBUTE = "state";
    private const string VISIBLE_STATE = "visible";
    private const int MAX_CELLS_PER_MEASURE = 12;
    private const int MAX_RESULT_TEXT = 20;

    private static readonly string[] _trueValues = ["1", "true"];

    private readonly CellCheckWorkbook _workbook;
    private readonly CellCheckPackage _package;

    private readonly HashSet<string> _hiddenSheets;
    private readonly Dictionary<string, SheetGrid?> _grids = new(StringComparer.Ordinal);

    private List<string>? _styleFormats;

    private WorkbookFacts(CellCheckPackage package, CellCheckWorkbook workbook, bool isDate1904, IReadOnlyList<WorkbookOutcomeCell> outcomeCells, int droppedOutcomeNames)
    {
        _package = package;
        _workbook = workbook;
        _hiddenSheets = [.. (package.Xml(CellCheckWorkbook.WORKBOOK_PART)?.Root?.Descendants(CellCheckWorkbook.SpreadsheetMl + "sheet") ?? [])
            .Where(static sheet => (string?)sheet.Attribute(STATE_ATTRIBUTE) is not (null or VISIBLE_STATE))
            .Select(static sheet => (string?)sheet.Attribute(NAME_ATTRIBUTE) ?? string.Empty)];
        IsDate1904 = isDate1904;
        OutcomeCells = outcomeCells;
        DroppedOutcomeNames = droppedOutcomeNames;
    }

    /// <summary>How many outcome names were left out because each refers to a range, a formula or another workbook.</summary>
    public int DroppedOutcomeNames { get; }

    /// <summary>True when the workbook counts dates from 1904, as some Mac workbooks do.</summary>
    public bool IsDate1904 { get; }

    /// <summary>The cells the template marks as outcomes; a name that refers to more than one cell, or to another workbook, is left out.</summary>
    public IReadOnlyList<WorkbookOutcomeCell> OutcomeCells { get; }

    /// <summary>The workbook's facts, or null when it is not a workbook the cell check can read.</summary>
    public static WorkbookFacts? Read(ReadOnlyMemory<byte> workbook)
    {
        var findings = new CellCheckFindings();
        if (CellCheckPackage.Read(CellCheckPackage.Bytes(workbook), true, findings) is not { } package
            || CellCheckWorkbook.Read(package) is not { } read)
        {
            return null;
        }

        bool isDate1904 = CountsFrom1904(package);
        List<(string Label, string? Cell)> named = [.. read.Names
            .Where(static name => name.Name.StartsWith(OUTCOME_NAME_PREFIX, StringComparison.OrdinalIgnoreCase) && name.Name.Length > OUTCOME_NAME_PREFIX.Length)
            .Select(static name => (name.Name[OUTCOME_NAME_PREFIX.Length..].Replace(LABEL_SPACE, " ", StringComparison.Ordinal), SingleCell(name.Formula)))];
        List<(string Label, string Cell)> kept = [.. named
            .Where(static outcome => outcome.Cell is not null)
            .Select(static outcome => (outcome.Label, outcome.Cell!))
            .Distinct()];
        HashSet<string> shared = [.. kept
            .GroupBy(static outcome => outcome.Label, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)];
        List<WorkbookOutcomeCell> outcomes = [.. kept.Select(outcome => new WorkbookOutcomeCell(
            shared.Contains(outcome.Label) && SheetCell.Parse(outcome.Cell) is { } parsed
                ? string.Format(CultureInfo.InvariantCulture, LABEL_WITH_SHEET, outcome.Label, parsed.Sheet)
                : outcome.Label,
            outcome.Cell))];
        return new WorkbookFacts(package, read, isDate1904, outcomes, named.Count - named.Count(static outcome => outcome.Cell is not null));
    }

    internal static bool CountsFrom1904(CellCheckPackage package)
    {
        XElement? properties = package.Xml(CellCheckWorkbook.WORKBOOK_PART)?.Root?.Element(CellCheckWorkbook.SpreadsheetMl + WORKBOOK_PROPERTIES);
        return _trueValues.Contains((string?)properties?.Attribute(DATE_1904_ATTRIBUTE), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <paramref name="value"/> as a cell in <paramref name="format"/> shows it, such as 18.4% for
    /// 0.18394 in <c>0.0%</c>. A format given as a number is a built-in format's id.
    /// </summary>
    public static string Shown(double value, string format, bool isDate1904)
    {
        return ExcelNumberText.Format(value, CodeOf(format), isDate1904, CultureInfo.InvariantCulture);
    }

    /// <summary>True when a cell in <paramref name="format"/>, a code or a built-in format's id, shows its number as a date or a time.</summary>
    public static bool IsDate(string format)
    {
        return ExcelNumberText.IsDateFormat(CodeOf(format));
    }

    private static string CodeOf(string format)
    {
        string code = int.TryParse(format, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            ? BuiltInNumberFormats.Code(id, CultureInfo.InvariantCulture)
            : format;
        return string.IsNullOrWhiteSpace(code) ? ExcelNumberText.GENERAL : code;
    }

    /// <summary>True where a shown value is only a symbol, such as an arrow, a tick or a dot: it has no letter and no digit. An empty value is not one.</summary>
    public static bool IsSymbol(string? shown)
    {
        return !string.IsNullOrWhiteSpace(shown) && !shown.Any(static character => char.IsLetter(character) || char.IsNumber(character));
    }

    /// <summary>
    /// <paramref name="value"/>, stored in <paramref name="cell"/> as text, as the cell shows it: a
    /// number in the cell's number format, anything else as it is; null when empty.
    /// </summary>
    public string? ShownIn(string cell, string? value)
    {
        return value is not null && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            ? Shown(number, FormatOf(cell), IsDate1904)
            : value;
    }

    /// <summary>The number format code of <paramref name="cell"/>, or a built-in format's id as text; <c>General</c> when it has none.</summary>
    public string FormatOf(string cell)
    {
        return SheetCell.Parse(cell) is { } parsed ? Grid(parsed.Sheet)?.Format(parsed.Cell) ?? ExcelNumberText.GENERAL : ExcelNumberText.GENERAL;
    }

    private string StyleFormat(XElement cell)
    {
        List<string> formats = _styleFormats ??= StyleFormats(_package);
        return int.TryParse((string?)cell.Attribute(STYLE_ATTRIBUTE), NumberStyles.None, CultureInfo.InvariantCulture, out int style) && style < formats.Count
            ? formats[style]
            : ExcelNumberText.GENERAL;
    }

    /// <summary>The number format of each cell style, in style order: its code when the workbook defines it, otherwise the built-in format's id.</summary>
    internal static List<string> StyleFormats(CellCheckPackage package)
    {
        if (package.Xml(STYLES_PART)?.Root is not { } styles)
        {
            return [];
        }

        Dictionary<string, string> custom = (styles.Element(CellCheckWorkbook.SpreadsheetMl + "numFmts")?.Elements(CellCheckWorkbook.SpreadsheetMl + "numFmt") ?? [])
            .Where(static format => (string?)format.Attribute(NUMBER_FORMAT_ID_ATTRIBUTE) is not null && (string?)format.Attribute(FORMAT_CODE_ATTRIBUTE) is not null)
            .GroupBy(static format => (string)format.Attribute(NUMBER_FORMAT_ID_ATTRIBUTE)!, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => (string)group.First().Attribute(FORMAT_CODE_ATTRIBUTE)!, StringComparer.Ordinal);
        return [.. (styles.Element(CellCheckWorkbook.SpreadsheetMl + "cellXfs")?.Elements(CellCheckWorkbook.SpreadsheetMl + "xf") ?? [])
            .Select(static format => (string?)format.Attribute(NUMBER_FORMAT_ID_ATTRIBUTE) ?? GENERAL_FORMAT_ID)
            .Select(id => custom.TryGetValue(id, out string? code) ? code : id)];
    }

    /// <summary>A cell as the runtime names it, <c>Sheet name!A1</c> with no quotes; null when it names no cell.</summary>
    public static string? RuntimeName(string cell)
    {
        return SheetCell.Parse(cell) is { } parsed ? parsed.Sheet + SHEET_SEPARATOR + parsed.Cell.Name : null;
    }

    /// <summary>The cells that store text, shared, inline or a formula's text result, up to <paramref name="max"/>, sheet by sheet.</summary>
    public IReadOnlyList<WorkbookTextCell> TextCells(int max)
    {
        List<WorkbookTextCell> found = [];
        foreach ((string sheet, string part) in _workbook.SheetParts)
        {
            if (_package.Xml(part)?.Root is not { } root)
            {
                continue;
            }

            foreach (XElement cell in root.Descendants(CellCheckWorkbook.SpreadsheetMl + "c"))
            {
                if (found.Count >= max)
                {
                    return found;
                }

                if (Text(cell) is { Length: > 0 } text && (string?)cell.Attribute(CELL_REFERENCE_ATTRIBUTE) is { } reference)
                {
                    found.Add(new WorkbookTextCell(CellName(sheet + SHEET_SEPARATOR + reference) ?? reference, text));
                }
            }
        }

        return found;
    }

    /// <summary>The typed numbers that <paramref name="wanted"/> accepts, up to <paramref name="max"/>, sheet by sheet. A formula's result is not typed, and a date is left out, since it stores a count of days.</summary>
    public IReadOnlyList<WorkbookNumberCell> TypedNumbers(Func<string, bool> wanted, int max)
    {
        List<WorkbookNumberCell> found = [];
        foreach ((string sheet, string part) in _workbook.SheetParts)
        {
            if (_package.Xml(part)?.Root is not { } root)
            {
                continue;
            }

            foreach (XElement cell in root.Descendants(CellCheckWorkbook.SpreadsheetMl + "c"))
            {
                if (found.Count >= max)
                {
                    return found;
                }

                if ((string?)cell.Attribute(TYPE_ATTRIBUTE) is null or NUMBER_TYPE
                    && cell.Element(CellCheckWorkbook.SpreadsheetMl + "f") is null
                    && cell.Element(CellCheckWorkbook.SpreadsheetMl + "v")?.Value is { Length: > 0 } value
                    && (string?)cell.Attribute(CELL_REFERENCE_ATTRIBUTE) is { } reference
                    && wanted(value)
                    && !IsDate(StyleFormat(cell)))
                {
                    found.Add(new WorkbookNumberCell(CellName(sheet + SHEET_SEPARATOR + reference) ?? reference, value));
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The label of each of <paramref name="cells"/>' rows: the text of the leftmost cell before it
    /// in its row that stores text, such as <c>Revenue</c> for <c>Inputs!C2</c>. When that text is an
    /// internal key, such as <c>is_revenue</c>, and a readable text follows it, the readable text is
    /// the label. A cell with no text to its left in its row, or that names no cell of this workbook,
    /// has none. Keyed by the cell as given.
    /// </summary>
    public IReadOnlyDictionary<string, string> RowLabels(IEnumerable<string> cells)
    {
        return Named(cells, static (grid, cell) => grid.Label(cell)?.Text);
    }

    /// <summary>
    /// The heading of each of <paramref name="cells"/>' columns as the sheet shows it, such as
    /// <c>FY2026</c>, <c>Month 3</c> or <c>Base case</c>. A cell whose column has no clear heading has
    /// none. Keyed by the cell as given.
    /// </summary>
    public IReadOnlyDictionary<string, string> ColumnHeadings(IEnumerable<string> cells)
    {
        return Named(cells, static (grid, cell) => grid.Heading(cell)?.Text);
    }

    /// <summary>
    /// The filled cells that stand before each of <paramref name="cells"/> in its row, after the row's
    /// label, up to <paramref name="perCell"/> each, as they show their values: the columns a new column
    /// was added beside, or the table's periods when an empty column sets it apart.
    /// </summary>
    public IReadOnlyList<WorkbookShownCell> FilledBefore(IEnumerable<string> cells, int perCell)
    {
        List<WorkbookShownCell> found = [];
        HashSet<string> listed = [.. cells];
        foreach (string name in listed)
        {
            if (SheetCell.Parse(name) is not { } parsed || Grid(parsed.Sheet) is not { } grid)
            {
                continue;
            }

            foreach (GridCell before in grid.Before(parsed.Cell).Take(perCell))
            {
                string cell = SheetCell.Name(parsed.Sheet, new CellPosition(before.Column, parsed.Cell.Row));
                if (!listed.Contains(cell) && !found.Exists(other => other.Cell == cell))
                {
                    found.Add(new WorkbookShownCell(cell, before.Shown));
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The formula cells of the rows a credit analyst reads first, by their labels: debt service and
    /// interest cover, covenants, leverage, liquidity, and ratings and scores (<see cref="CreditMeasures"/>).
    /// A formula that writes a sentence is no result.
    /// Hidden sheets are left out. In a row that has columns headed by a period, only those are
    /// given, since the others, such as the months of a year counted from 1, lead up to them. Whole
    /// rows, the first kinds first, up to the first that would pass <paramref name="max"/> cells, and at most
    /// <see cref="MAX_CELLS_PER_MEASURE"/> cells a row.
    /// </summary>
    /// <remarks>The sheets are read for this alone and let go, since a workbook's cells are too large to hold while the gate waits for the recalculation.</remarks>
    public IReadOnlyList<string> CreditMeasureCells(int max, CancellationToken cancellationToken)
    {
        List<(int Rank, string Sheet, SheetGrid Grid, List<CellPosition> Values)> rows = [];
        foreach (string sheet in _workbook.SheetParts.Keys.Where(sheet => !_hiddenSheets.Contains(sheet)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadGrid(sheet) is not { } grid)
            {
                continue;
            }

            foreach (int row in grid.Rows)
            {
                List<GridCell> labels = [.. grid.Row(row).TakeWhile(static (cell, index) => cell.Text is not null && (index == 0 || !cell.HasFormula))];
                if (labels.Select(static label => CreditMeasures.Rank(label.Text!)).Min() is not { } rank)
                {
                    continue;
                }

                List<CellPosition> values = [.. grid.Row(row).Skip(labels.Count).Where(static cell => cell.HasFormula && cell.Text is not { Length: > MAX_RESULT_TEXT } && CanTurnIntoAFigure(cell)).Select(cell => new CellPosition(cell.Column, row))];
                if (values.Count > 0)
                {
                    rows.Add((rank, sheet, grid, values));
                }
            }
        }

        List<string> chosen = [];
        foreach ((_, string sheet, SheetGrid grid, List<CellPosition> values) in rows.OrderBy(static row => row.Rank))
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<CellPosition> periods = [.. values.Where(cell => grid.Heading(cell)?.Kind == HeadingKind.Period).Take(MAX_CELLS_PER_MEASURE)];
            List<CellPosition> cells = periods.Count > 0 ? periods : [.. values.Take(MAX_CELLS_PER_MEASURE)];
            if (chosen.Count + cells.Count > max)
            {
                break;
            }

            chosen.AddRange(cells.Select(cell => SheetCell.Name(sheet, cell)));
        }

        return chosen;
    }

    /// <summary>False for a symbol such as an arrow. A dash stands for nil or for no figure yet, so it is not one here.</summary>
    private static bool CanTurnIntoAFigure(GridCell cell)
    {
        string shown = cell.Shown;
        return !IsSymbol(shown) || shown.Any(static character => char.GetUnicodeCategory(character) == UnicodeCategory.DashPunctuation);
    }

    private Dictionary<string, string> Named(IEnumerable<string> cells, Func<SheetGrid, CellPosition, string?> nameOf)
    {
        Dictionary<string, string> names = new(StringComparer.Ordinal);
        foreach (string cell in cells.Distinct(StringComparer.Ordinal))
        {
            if (SheetCell.Parse(cell) is { } parsed && Grid(parsed.Sheet) is { } grid && nameOf(grid, parsed.Cell) is { } name)
            {
                names[cell] = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            }
        }

        return names;
    }

    /// <summary>The filled cells of a sheet, read once; null when the workbook has no such sheet it can read.</summary>
    private SheetGrid? Grid(string sheet)
    {
        if (!_workbook.SheetParts.TryGetValue(sheet, out string? part))
        {
            return null;
        }

        if (!_grids.TryGetValue(part, out SheetGrid? grid))
        {
            grid = ReadGrid(sheet);
            _grids[part] = grid;
        }

        return grid;
    }

    private SheetGrid? ReadGrid(string sheet)
    {
        return SheetGrid.Read(_package, _workbook.SheetParts[sheet], _workbook.SharedStrings, IsDate1904, StyleFormat);
    }

    private string? Text(XElement cell)
    {
        string? value = cell.Element(CellCheckWorkbook.SpreadsheetMl + "v")?.Value;
        return (string?)cell.Attribute(TYPE_ATTRIBUTE) switch
        {
            SHARED_STRING_TYPE => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index < _workbook.SharedStrings.Count
                ? _workbook.SharedStrings[index]
                : null,
            INLINE_STRING_TYPE => cell.Element(CellCheckWorkbook.SpreadsheetMl + "is") is { } inline ? CellCheckWorkbook.Text(inline) : null,
            FORMULA_STRING_TYPE => value,
            _ => null,
        };
    }

    /// <summary>
    /// A cell with its sheet, written <c>Sheet name!A1</c> as the runtime writes it or quoted as
    /// Excel writes it, named as the cell check names it; null when it names no cell.
    /// </summary>
    public static string? CellName(string cell)
    {
        return SheetCell.Parse(cell) is { } parsed ? SheetCell.Name(parsed.Sheet, parsed.Cell) : null;
    }

    /// <summary>A defined name's formula, named as the cell check names a cell, when it refers to exactly one cell of this workbook; null otherwise.</summary>
    private static string? SingleCell(string formula)
    {
        string trimmed = formula.Trim();
        return trimmed.Contains('[', StringComparison.Ordinal) || trimmed.Contains(':', StringComparison.Ordinal) ? null : CellName(trimmed);
    }
}
