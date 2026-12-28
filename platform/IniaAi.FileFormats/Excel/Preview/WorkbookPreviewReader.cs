using System.Globalization;
using System.Xml.Linq;
using IniaAi.FileFormats.Excel.CellCheck;
using NamedCell = IniaAi.FileFormats.Excel.CellCheck.SheetCell;

namespace IniaAi.FileFormats.Excel.Preview;

/// <summary>
/// Compares two copies of a workbook cell by cell and pictures the sheets around the cells that differ
/// (<see cref="WorkbookPreview"/>). The packages are read under the cell check's limits. Each sheet that changed is
/// streamed twice: once to find what differs and once to read the window, which holds at most
/// <see cref="MAX_ROWS"/> rows and <see cref="MAX_COLUMNS"/> columns. A sheet whose part is the same in both copies is
/// not read.
/// </summary>
public static class WorkbookPreviewReader
{
    public const int MAX_ROWS = 80;
    public const int MAX_COLUMNS = 30;

    /// <summary>The most sheets with rows; the others only count what differs on them.</summary>
    public const int MAX_SHEETS = 10;

    /// <summary>The most characters of one cell's text or formula.</summary>
    public const int MAX_TEXT = 1000;

    /// <summary>The most characters of all the texts and formulas a preview holds, the ones before included. A sheet that reaches it ends there, and its other rows are counted.</summary>
    public const int MAX_CHARACTERS = 1_000_000;

    private const int MAX_MERGES = 200;
    private const int MAX_FROZEN_ROWS = 6;
    private const int MAX_FROZEN_COLUMNS = 3;
    private const int HEADING_ROWS = 5;
    private const int LABEL_COLUMNS = 2;
    private const int LAST_COLUMN = 16384;
    private const double DEFAULT_WIDTH = 8.43;
    private const string CUT = "…";
    private const string VISIBLE = "visible";
    private const string FROZEN = "frozen";

    /// <summary>The preview, or null when one of the copies cannot be read.</summary>
    public static WorkbookPreview? Read(ReadOnlyMemory<byte> before, ReadOnlyMemory<byte> after, PreviewFocus focus, CancellationToken cancellationToken)
    {
        var findings = new CellCheckFindings();
        if (CellCheckPackage.Read(CellCheckPackage.Bytes(before), true, findings) is not { } beforePackage
            || CellCheckPackage.Read(CellCheckPackage.Bytes(after), false, findings) is not { } afterPackage
            || CellCheckWorkbook.Read(beforePackage) is not { } beforeWorkbook
            || CellCheckWorkbook.Read(afterPackage) is not { } afterWorkbook)
        {
            return null;
        }

        try
        {
            return Read(beforePackage, beforeWorkbook, afterPackage, afterWorkbook, focus, cancellationToken);
        }
        catch (SheetUnreadableException)
        {
            return null;
        }
    }

    private static WorkbookPreview Read(
        CellCheckPackage beforePackage,
        CellCheckWorkbook beforeWorkbook,
        CellCheckPackage afterPackage,
        CellCheckWorkbook afterWorkbook,
        PreviewFocus focus,
        CancellationToken cancellationToken)
    {
        CellLooks looks = CellLooks.Read(afterPackage);
        bool isDate1904 = WorkbookFacts.CountsFrom1904(afterPackage);
        ILookup<string, CellPosition> wanted = focus.Cells.Select(NamedCell.Parse).OfType<(string Sheet, CellPosition Cell)>()
            .ToLookup(static cell => cell.Sheet, static cell => cell.Cell, StringComparer.OrdinalIgnoreCase);
        ILookup<string, (CellPosition Cell, string? Shown)> known = focus.ShownBefore
            .Select(static entry => (Parsed: NamedCell.Parse(entry.Key), entry.Value))
            .Where(static entry => entry.Parsed is not null)
            .ToLookup(static entry => entry.Parsed!.Value.Sheet, static entry => (entry.Parsed!.Value.Cell, entry.Value), StringComparer.OrdinalIgnoreCase);
        bool sameStrings = beforeWorkbook.SharedStrings.SequenceEqual(afterWorkbook.SharedStrings);

        List<PreviewSheet> sheets = [];
        List<(int Place, SheetPicture Picture)> changed = [];
        foreach (XElement listed in afterPackage.Xml(CellCheckWorkbook.WORKBOOK_PART)!.Root!.Descendants(CellCheckWorkbook.SpreadsheetMl + "sheet"))
        {
            string name = (string?)listed.Attribute("name") ?? string.Empty;
            if (!afterWorkbook.SheetParts.TryGetValue(name, out string? part))
            {
                continue;
            }

            var sheet = new PreviewSheet(name) { Hidden = ((string?)listed.Attribute("state") ?? VISIBLE) != VISIBLE };
            bool same = sameStrings && beforeWorkbook.SheetParts.GetValueOrDefault(name) == part && beforePackage.SameContent(part, afterPackage);
            if (!same || wanted.Contains(name) || known.Contains(name))
            {
                var pair = new SheetPair(beforePackage, beforeWorkbook, afterPackage, afterWorkbook, name);
                Dictionary<CellPosition, string?> shownBefore = known[name].DistinctBy(static entry => entry.Cell).ToDictionary(static entry => entry.Cell, static entry => entry.Shown);
                var picture = new SheetPicture(pair, looks, isDate1904, [.. wanted[name]], shownBefore, focus.ListsEveryMove);
                picture.Compare(cancellationToken);
                sheet = sheet with { Edited = picture.Count.Edited, Moved = picture.Count.Moved, Unknown = picture.Unknown };
                if (sheet.Edited + sheet.Moved > 0 || picture.IsWanted)
                {
                    changed.Add((sheets.Count, picture));
                }
            }

            sheets.Add(sheet);
        }

        int room = MAX_CHARACTERS;
        foreach ((int place, SheetPicture picture) in changed
            .OrderByDescending(static entry => entry.Picture.Count.Edited > 0)
            .ThenByDescending(static entry => entry.Picture.IsWanted)
            .ThenByDescending(static entry => entry.Picture.Count.Moved)
            .Take(MAX_SHEETS))
        {
            sheets[place] = picture.Draw(sheets[place], room, cancellationToken);
            room -= sheets[place].Rows.Sum(static row => Characters(row.Cells));
        }

        return new WorkbookPreview(sheets, looks.Used);
    }

    private static int Characters(IReadOnlyList<PreviewCell> cells)
    {
        return cells.Sum(static cell => (cell.Shown?.Length ?? 0) + (cell.Formula?.Length ?? 0) + (cell.WasShown?.Length ?? 0) + (cell.WasFormula?.Length ?? 0));
    }

    /// <summary>One sheet: what differs on it, then the window around that.</summary>
    private sealed class SheetPicture(SheetPair pair, CellLooks looks, bool isDate1904, IReadOnlyList<CellPosition> wanted, Dictionary<CellPosition, string?> listed, bool listsEveryMove)
    {
        private readonly Dictionary<int, CellCount> _rowCounts = [];
        private readonly Dictionary<int, CellCount> _columnCounts = [];
        private readonly HashSet<int> _hiddenRows = [];
        private readonly List<int> _editedRows = [];
        private readonly SortedSet<int> _editedColumns = [];
        private CellPosition? _firstMoved;
        private int _lastRow;
        private int _lastColumn;

        public CellCount Count { get; private set; }

        public int Unknown { get; private set; }

        public bool IsWanted => wanted.Count > 0;

        public void Compare(CancellationToken cancellationToken)
        {
            foreach (PairedRow row in pair.Rows(int.MaxValue, cancellationToken))
            {
                if (row.Element is { } element && (CellLooks.IsOn(element.Attribute("hidden")) || (string?)element.Attribute("ht") == "0"))
                {
                    _ = _hiddenRows.Add(row.Index);
                }

                foreach (int column in row.Columns)
                {
                    XElement? old = row.Before.GetValueOrDefault(column);
                    XElement? current = row.After.GetValueOrDefault(column);
                    var position = new CellPosition(column, row.Index);
                    CellDifference difference = Difference(position, old, current);
                    Unknown += difference == CellDifference.Unknown ? 1 : 0;
                    PreviewMark? mark = MarkOf(difference);
                    if (mark is { } differs)
                    {
                        Add(position, differs);
                    }

                    if (mark is not null || pair.ReadAfter(current).Stored is not null || current?.Element(CellContent.Formula) is not null)
                    {
                        _lastRow = Math.Max(_lastRow, row.Index);
                        _lastColumn = Math.Max(_lastColumn, column);
                    }
                }
            }
        }

        /// <summary><paramref name="sheet"/> with its window, down to the last row that keeps the texts within <paramref name="room"/> characters; as it is when not one row does.</summary>
        public PreviewSheet Draw(PreviewSheet sheet, int room, CancellationToken cancellationToken)
        {
            XElement? view = Setting("sheetViews")?.Elements().FirstOrDefault();
            CellPosition frozen = Frozen(view);
            List<ColumnRange> ranges = [.. (Setting("cols")?.Elements() ?? []).Select(ColumnRange.Of).OfType<ColumnRange>()];
            HashSet<int> hiddenColumns = [.. Enumerable.Range(1, _lastColumn).Where(column => ranges.Exists(range => range.Hidden && range.Contains(column)))];
            _ = _hiddenRows.RemoveWhere(row => row > _lastRow);

            List<CellPosition> centres = [.. wanted.Where(cell => cell.Row <= _lastRow && cell.Column <= _lastColumn)];
            if (_editedRows.Count + centres.Count == 0 && _firstMoved is { } moved)
            {
                centres.Add(moved);
            }

            SortedSet<int> rows = PreviewWindow.Choose(_lastRow, MAX_ROWS, Math.Max(frozen.Row, HEADING_ROWS), [.. _editedRows.Concat(centres.Select(static cell => cell.Row)).Distinct()], _hiddenRows);
            SortedSet<int> columns = PreviewWindow.Choose(_lastColumn, MAX_COLUMNS, Math.Max(frozen.Column, LABEL_COLUMNS), [.. _editedColumns.Concat(centres.Select(static cell => cell.Column)).Distinct()], hiddenColumns);
            double defaultWidth = Width(Setting("sheetFormatPr")?.Attribute("defaultColWidth")) ?? DEFAULT_WIDTH;
            Dictionary<int, List<PreviewCell>> cells = [];
            foreach (PairedRow row in pair.Rows(rows.Max, cancellationToken).Where(row => rows.Contains(row.Index)))
            {
                List<PreviewCell> filled = Cells(row, columns);
                room -= Characters(filled);
                if (room < 0)
                {
                    _ = rows.RemoveWhere(index => index >= row.Index);
                    break;
                }

                cells[row.Index] = filled;
            }

            if (rows.Count == 0)
            {
                return sheet;
            }

            return sheet with
            {
                RightToLeft = CellLooks.IsOn(view?.Attribute("rightToLeft")),
                FrozenRows = rows.Count(row => row <= frozen.Row),
                FrozenColumns = columns.Count(column => column <= frozen.Column),
                Columns = [.. columns.Select(column => new PreviewColumn(column, ranges.Find(range => range.Contains(column))?.Width ?? defaultWidth, hiddenColumns.Contains(column)))],
                Rows = [.. rows.Select(row => new PreviewRow(row, _hiddenRows.Contains(row), cells.GetValueOrDefault(row) ?? []))],
                Merges = [.. Merges(rows, columns)],
                RowGaps = PreviewWindow.Gaps(rows, _lastRow, _rowCounts, _hiddenRows),
                ColumnGaps = PreviewWindow.Gaps(columns, _lastColumn, _columnCounts, hiddenColumns),
            };
        }

        private void Add(CellPosition cell, PreviewMark mark)
        {
            Count = Count.With(mark);
            _rowCounts[cell.Row] = _rowCounts.GetValueOrDefault(cell.Row).With(mark);
            _columnCounts[cell.Column] = _columnCounts.GetValueOrDefault(cell.Column).With(mark);
            if (mark == PreviewMark.Moved)
            {
                _firstMoved ??= cell;
                return;
            }

            _ = _editedColumns.Add(cell.Column);
            if (_editedRows.Count == 0 || _editedRows[^1] != cell.Row)
            {
                _editedRows.Add(cell.Row);
            }
        }

        private List<PreviewCell> Cells(PairedRow row, SortedSet<int> columns)
        {
            List<PreviewCell> cells = [];
            foreach (int column in row.Columns.Where(columns.Contains))
            {
                XElement? old = row.Before.GetValueOrDefault(column);
                XElement? current = row.After.GetValueOrDefault(column);
                var position = new CellPosition(column, row.Index);
                PreviewMark? mark = MarkOf(Difference(position, old, current));
                CellReading now = pair.ReadAfter(current);
                string? formula = Cut(pair.FormulaAfter(current, position));
                int? style = looks.Place(StyleOf(current ?? old));
                if (mark is null && now.Stored is null && formula is null && style is null)
                {
                    continue;
                }

                cells.Add(new PreviewCell(column)
                {
                    Shown = Shown(now, current),
                    Formula = formula,
                    IsNumber = now.Number is not null,
                    Style = style,
                    Mark = mark,
                    WasShown = mark is null ? null : listed.TryGetValue(position, out string? before) ? Text(before) : Shown(pair.ReadBefore(old), old),
                    WasFormula = mark == PreviewMark.Edited ? Cut(pair.FormulaBefore(old, position)) : null,
                });
            }

            return cells;
        }

        private CellDifference Difference(CellPosition position, XElement? old, XElement? current)
        {
            return pair.Compare(position, old, current, listed.ContainsKey(position), listsEveryMove);
        }

        private static PreviewMark? MarkOf(CellDifference difference)
        {
            return difference switch
            {
                CellDifference.Edited => PreviewMark.Edited,
                CellDifference.Moved => PreviewMark.Moved,
                _ => null,
            };
        }

        private string? Shown(CellReading reading, XElement? cell)
        {
            return reading.Number is { } number ? Text(WorkbookFacts.Shown(number, looks.Format(StyleOf(cell)), isDate1904)) : Cut(reading.Stored);
        }

        /// <summary>A value as its cell shows it, without the spaces a number format pads it with; null when nothing is left.</summary>
        private static string? Text(string? shown)
        {
            return shown?.Trim() is { Length: > 0 } text ? Cut(text) : null;
        }

        private static int StyleOf(XElement? cell)
        {
            return CellLooks.Number(cell?.Attribute(CellContent.STYLE)) ?? 0;
        }

        private static string? Cut(string? text)
        {
            return text is { Length: > MAX_TEXT } ? text[..MAX_TEXT] + CUT : text;
        }

        private XElement? Setting(string name)
        {
            return pair.Settings.FirstOrDefault(setting => setting.Name == CellCheckWorkbook.SpreadsheetMl + name);
        }

        /// <summary>The last row and column of the frozen panes, 0 for none; a pane too large to leave room for the sheet does not count.</summary>
        private static CellPosition Frozen(XElement? view)
        {
            if (view?.Element(CellCheckWorkbook.SpreadsheetMl + "pane") is not { } pane || ((string?)pane.Attribute("state"))?.StartsWith(FROZEN, StringComparison.Ordinal) is not true)
            {
                return default;
            }

            CellPosition start = CellPosition.Parse((string?)view.Attribute("topLeftCell")) ?? new CellPosition(1, 1);
            int rows = CellLooks.Number(pane.Attribute("ySplit")) is { } down and > 0 ? start.Row - 1 + down : 0;
            int columns = CellLooks.Number(pane.Attribute("xSplit")) is { } across and > 0 ? start.Column - 1 + across : 0;
            return new CellPosition(columns <= MAX_FROZEN_COLUMNS ? columns : 0, rows <= MAX_FROZEN_ROWS ? rows : 0);
        }

        private IEnumerable<string> Merges(SortedSet<int> rows, SortedSet<int> columns)
        {
            return (Setting("mergeCells")?.Elements() ?? [])
                .Select(static merge => CellBox.Parse((string?)merge.Attribute(CellContent.RANGE)))
                .OfType<CellBox>()
                .Where(box => rows.GetViewBetween(box.FirstRow, box.LastRow).Count > 0 && columns.GetViewBetween(box.FirstColumn, box.LastColumn).Count > 0)
                .Take(MAX_MERGES)
                .Select(static box => box.Span());
        }

        private static double? Width(XAttribute? attribute)
        {
            return double.TryParse((string?)attribute, NumberStyles.Float, CultureInfo.InvariantCulture, out double width) ? width : null;
        }

        /// <summary>Columns next to each other that share a width.</summary>
        private sealed record ColumnRange(int First, int Last, double? Width, bool Hidden)
        {
            public static ColumnRange? Of(XElement column)
            {
                double? width = SheetPicture.Width(column.Attribute("width"));
                return CellLooks.Number(column.Attribute("min")) is { } first
                    ? new ColumnRange(first, CellLooks.Number(column.Attribute("max")) ?? LAST_COLUMN, width, CellLooks.IsOn(column.Attribute("hidden")) || width == 0)
                    : null;
            }

            public bool Contains(int column)
            {
                return column >= First && column <= Last;
            }
        }
    }
}
