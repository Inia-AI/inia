using System.Globalization;
using System.Xml.Linq;
using IniaAi.FileFormats.Excel.CellCheck;

namespace IniaAi.FileFormats.Excel.Preview;

/// <summary>One worksheet in two copies of a workbook, read together row by row, so a sheet of any size costs one row of memory a copy.</summary>
internal sealed class SheetPair(CellCheckPackage beforePackage, CellCheckWorkbook before, CellCheckPackage afterPackage, CellCheckWorkbook after, string name)
{
    private const string ARRAY_TYPE = "array";
    private const string DATA_TABLE_TYPE = "dataTable";
    private const string NUMBER_TYPE = "n";
    private const double TOLERANCE = 1e-9;
    private const int ROWS_BETWEEN_CHECKS = 500;

    private readonly SharedFormulas _sharedBefore = new();
    private readonly SharedFormulas _sharedAfter = new();

    /// <summary>The ranges an array formula or a what-if data table fills past its own cell: their cells hold results and no formula of their own.</summary>
    private readonly List<CellBox> _filled = [];

    public string Name => name;

    /// <summary>The later sheet's settings: everything it holds besides its rows, once <see cref="Rows"/> was read to its end.</summary>
    public IReadOnlyList<XElement> Settings { get; private set; } = [];

    /// <summary>Each row either copy holds, in order. The first reading to the end notes the formulas that several cells share.</summary>
    /// <param name="last">The row to stop after.</param>
    public IEnumerable<PairedRow> Rows(int last, CancellationToken cancellationToken)
    {
        using SheetStream? earlier = before.SheetParts.TryGetValue(name, out string? part) ? SheetStream.Open(beforePackage, part) : null;
        using SheetStream later = SheetStream.Open(afterPackage, after.SheetParts[name]);
        bool first = Settings.Count == 0;
        var beforeRows = new RowCursor(earlier);
        var afterRows = new RowCursor(later);
        int read = 0;
        while (Math.Min(beforeRows.Index, afterRows.Index) is var index && index <= last && index != RowCursor.END)
        {
            if (++read % ROWS_BETWEEN_CHECKS == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            XElement? old = beforeRows.Index == index ? beforeRows.Row : null;
            XElement? current = afterRows.Index == index ? afterRows.Row : null;
            if (first)
            {
                Note(old, _sharedBefore, null);
                Note(current, _sharedAfter, _filled);
            }

            yield return new PairedRow(index, current, Cells(old), Cells(current));
            if (old is not null)
            {
                beforeRows.Next();
            }

            if (current is not null)
            {
                afterRows.Next();
            }
        }

        if (first)
        {
            Settings = later.Outside;
        }
    }

    /// <summary>
    /// How a cell differs. A typed value or a formula is an edit as soon as it is another one. The result of a formula
    /// moved when the check of the change lists it; otherwise the two stored results decide, unless the check lists every
    /// result that moved.
    /// </summary>
    /// <param name="listed">True when the check of the change lists the cell.</param>
    /// <param name="listsEveryMove">True when a result the check does not list did not move.</param>
    public CellDifference Compare(CellPosition position, XElement? old, XElement? current, bool listed, bool listsEveryMove)
    {
        if (!SameFormula(position, old, current))
        {
            return CellDifference.Edited;
        }

        CellReading was = ReadBefore(old);
        CellReading now = ReadAfter(current);
        bool isSame = was.Stored == now.Stored || (was.Number is not null && was.Number == now.Number);
        if (isSame && !listed)
        {
            return CellDifference.None;
        }

        if (current?.Element(CellContent.Formula) is null && !_filled.Exists(box => box.Contains(position)))
        {
            return isSame ? CellDifference.None : CellDifference.Edited;
        }

        if (listed)
        {
            return CellDifference.Moved;
        }

        if (listsEveryMove || IsRounding(was, now))
        {
            return CellDifference.None;
        }

        return was.Stored is null ? CellDifference.Unknown : CellDifference.Moved;
    }

    public CellReading ReadBefore(XElement? cell)
    {
        return Read(cell, before.SharedStrings);
    }

    public CellReading ReadAfter(XElement? cell)
    {
        return Read(cell, after.SharedStrings);
    }

    public string? FormulaBefore(XElement? cell, CellPosition position)
    {
        return Formula(cell, position, _sharedBefore);
    }

    public string? FormulaAfter(XElement? cell, CellPosition position)
    {
        return Formula(cell, position, _sharedAfter);
    }

    private static CellReading Read(XElement? cell, IReadOnlyList<string> strings)
    {
        if (cell is null || CellContent.Value(cell, strings) is not { Length: > 0 } stored)
        {
            return default;
        }

        return (string?)cell.Attribute(CellContent.TYPE) is null or NUMBER_TYPE && double.TryParse(stored, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            ? new CellReading(stored, number)
            : new CellReading(stored, null);
    }

    /// <summary>True when two results differ only in their last digits, as two programs calculate them.</summary>
    private static bool IsRounding(CellReading was, CellReading now)
    {
        return was.Number is { } old && now.Number is { } current && Math.Abs(old - current) <= TOLERANCE * Math.Max(Math.Abs(old), Math.Abs(current));
    }

    /// <summary>Compares the formulas as the cells hold them, and moves a shared one to its cell only when the two groups differ.</summary>
    private bool SameFormula(CellPosition position, XElement? old, XElement? current)
    {
        XElement? was = old?.Element(CellContent.Formula);
        XElement? now = current?.Element(CellContent.Formula);
        if (was is null || now is null)
        {
            return was is null && now is null;
        }

        return (was.Value.Length == 0 && now.Value.Length == 0 && _sharedBefore.SameGroup(was, now, _sharedAfter))
            || Formula(old, position, _sharedBefore) == Formula(current, position, _sharedAfter);
    }

    /// <summary>The cell's formula, a shared one as Excel shows it in that cell; null when it has none.</summary>
    private static string? Formula(XElement? cell, CellPosition position, SharedFormulas shared)
    {
        return cell is not null && shared.FormulaOf(cell, position, wholeLines: true) is { Length: > 0 } formula ? formula : null;
    }

    private static void Note(XElement? row, SharedFormulas shared, List<CellBox>? filled)
    {
        foreach (XElement cell in row?.Elements(CellContent.Cell) ?? [])
        {
            if (cell.Element(CellContent.Formula) is not { } formula || CellContent.Position(cell) is not { } position)
            {
                continue;
            }

            shared.Register(cell, position);
            if ((string?)formula.Attribute(CellContent.TYPE) is ARRAY_TYPE or DATA_TABLE_TYPE && CellBox.Parse((string?)formula.Attribute(CellContent.RANGE)) is { } box && box != CellBox.Of(position))
            {
                filled?.Add(box);
            }
        }
    }

    private static Dictionary<int, XElement> Cells(XElement? row)
    {
        Dictionary<int, XElement> cells = [];
        foreach (XElement cell in row?.Elements(CellContent.Cell) ?? [])
        {
            if (CellContent.Position(cell) is { } position)
            {
                cells[position.Column] = cell;
            }
        }

        return cells;
    }

    /// <summary>The rows of one copy, by number; a copy without the sheet has none.</summary>
    private sealed class RowCursor
    {
        public const int END = int.MaxValue;

        private readonly SheetStream? _sheet;

        public RowCursor(SheetStream? sheet)
        {
            _sheet = sheet;
            Next();
        }

        public XElement? Row { get; private set; }

        public int Index { get; private set; }

        public void Next()
        {
            Row = _sheet?.NextRow();
            Index = Row is null ? END : CellLooks.Number(Row.Attribute(CellContent.REFERENCE)) ?? Index + 1;
        }
    }
}

/// <summary>How a cell of the later copy differs from the earlier one.</summary>
internal enum CellDifference
{
    None,

    /// <summary>Another typed value or another formula.</summary>
    Edited,

    /// <summary>The same formula with another result.</summary>
    Moved,

    /// <summary>A result that may have moved or not: the earlier copy stores none, and the check does not list every move.</summary>
    Unknown,
}

/// <summary>What a cell stores; <see cref="Number"/> is set when it is a number.</summary>
internal readonly record struct CellReading(string? Stored, double? Number);

/// <param name="Element">The later copy's row, for its settings; null when only the earlier copy holds it.</param>
internal sealed record PairedRow(int Index, XElement? Element, IReadOnlyDictionary<int, XElement> Before, IReadOnlyDictionary<int, XElement> After)
{
    /// <summary>The columns either copy holds a cell in, in order.</summary>
    public IEnumerable<int> Columns => Before.Keys.Union(After.Keys).Order();
}
