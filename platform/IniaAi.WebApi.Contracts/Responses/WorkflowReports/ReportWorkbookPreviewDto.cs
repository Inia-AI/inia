using System.Text.Json.Serialization;

namespace IniaAi.WebApi.Contracts.Responses.WorkflowReports;

/// <summary>
/// A read-only picture of the sheets around the cells that differ between two files of a workbook, as the later file
/// shows them. It holds a window of each sheet, and counts what it leaves out.
/// </summary>
public sealed record ReportWorkbookPreviewDto
{
    /// <summary>Every worksheet, in the workbook's order. One with no difference, or past the preview's limits, has no rows.</summary>
    public List<ReportWorkbookPreviewSheetDto> Sheets { get; init; } = [];

    /// <summary>The looks the cells name by their place in this list.</summary>
    public List<ReportWorkbookPreviewStyleDto> Styles { get; init; } = [];
}

/// <summary>One worksheet of a workbook preview.</summary>
public sealed record ReportWorkbookPreviewSheetDto
{
    /// <summary>The sheet's name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>True when the workbook hides the sheet.</summary>
    public bool Hidden { get; init; }

    /// <summary>True when the sheet runs from right to left, with column A on the right.</summary>
    public bool RightToLeft { get; init; }

    /// <summary>How many input cells differ on the whole sheet, in the window or not.</summary>
    public int Edited { get; init; }

    /// <summary>How many formula results the change moved on the whole sheet, in the window or not.</summary>
    public int Moved { get; init; }

    /// <summary>
    /// How many formula results on the whole sheet may have moved or not: the earlier file stores no result for them, and
    /// the platform's check does not list every result that moved. They are not marked and not in <see cref="Moved"/>.
    /// Always 0 when the check lists every result that moved; a cell its recalculation could not calculate is then one of
    /// the draft's <c>keptCells</c>.
    /// </summary>
    public int Unknown { get; init; }

    /// <summary>How many of the first <see cref="Rows"/> the workbook freezes.</summary>
    public int FrozenRows { get; init; }

    /// <summary>How many of the first <see cref="Columns"/> the workbook freezes.</summary>
    public int FrozenColumns { get; init; }

    /// <summary>The columns of the window, from the first.</summary>
    public List<ReportWorkbookPreviewColumnDto> Columns { get; init; } = [];

    /// <summary>The rows of the window, from the top, empty ones included.</summary>
    public List<ReportWorkbookPreviewRowDto> Rows { get; init; } = [];

    /// <summary>The merged ranges the window touches, such as <c>A1:D1</c>.</summary>
    public List<string> Merges { get; init; } = [];

    /// <summary>The rows left out, up to the last that holds something.</summary>
    public List<ReportWorkbookPreviewGapDto> RowGaps { get; init; } = [];

    /// <summary>The columns left out, up to the last that holds something.</summary>
    public List<ReportWorkbookPreviewGapDto> ColumnGaps { get; init; } = [];
}

/// <summary>A column of a workbook preview.</summary>
public sealed record ReportWorkbookPreviewColumnDto
{
    /// <summary>The column's number: 1 is column A.</summary>
    public int Index { get; init; }

    /// <summary>The width in characters, as the workbook states it.</summary>
    public double Width { get; init; }

    /// <summary>True when the workbook hides the column; it is in the window because a change is on it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Hidden { get; init; }
}

/// <summary>A row of a workbook preview.</summary>
public sealed record ReportWorkbookPreviewRowDto
{
    /// <summary>The row's number, from 1.</summary>
    public int Index { get; init; }

    /// <summary>True when the workbook hides the row; it is in the window because a change is on it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Hidden { get; init; }

    /// <summary>The cells that hold something or have a look of their own.</summary>
    public List<ReportWorkbookPreviewCellDto> Cells { get; init; } = [];
}

/// <summary>A cell of a workbook preview. A property with no value is left out of the answer.</summary>
public sealed record ReportWorkbookPreviewCellDto
{
    /// <summary>The mark of an input cell that differs.</summary>
    public const string EDITED = "edited";

    /// <summary>
    /// The mark of a formula that is the same and that the change gives another result. When the platform recalculated
    /// the proposed file and lists every result that moved, only those have it: a result the two files store differently
    /// for another reason, such as the days since a date, has no mark. Otherwise every result the two files store
    /// differently has it.
    /// </summary>
    public const string MOVED = "moved";

    /// <summary>The number of the cell's column.</summary>
    public int Column { get; init; }

    /// <summary>The value as the cell shows it, such as 18.4%; absent when the cell is empty, and when the file stores no result for its <see cref="Formula"/>. A text over 1,000 characters is cut and ends in an ellipsis.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Shown { get; init; }

    /// <summary>The cell's formula, without the equals sign; absent when it holds none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Formula { get; init; }

    /// <summary><see cref="EDITED"/> or <see cref="MOVED"/>; absent when the cell does not differ.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mark { get; init; }

    /// <summary>
    /// On a marked cell, the value before as the cell showed it; absent when it was empty. For a cell the platform's check
    /// lists it is the value the check gives, as the draft lists it, and not an out-of-date one the earlier file stores.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WasShown { get; init; }

    /// <summary>On an edited cell, the formula before; absent when it held none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WasFormula { get; init; }

    /// <summary>True when the cell holds a number or a date.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsNumber { get; init; }

    /// <summary>The place of the cell's look in <see cref="ReportWorkbookPreviewDto.Styles"/>; absent for a plain cell.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Style { get; init; }
}

/// <summary>Rows or columns a workbook preview leaves out, with what differs on them.</summary>
public sealed record ReportWorkbookPreviewGapDto
{
    /// <summary>The number of the first row or column left out.</summary>
    public int First { get; init; }

    /// <summary>The number of the last row or column left out.</summary>
    public int Last { get; init; }

    /// <summary>How many input cells differ on them.</summary>
    public int Edited { get; init; }

    /// <summary>How many formula results differ on them.</summary>
    public int Moved { get; init; }

    /// <summary>True when the workbook itself hides every one of them.</summary>
    public bool Hidden { get; init; }
}

/// <summary>How a cell of a workbook preview looks. A property with no value is left out of the answer.</summary>
public sealed record ReportWorkbookPreviewStyleDto
{
    /// <summary>True for bold text.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Bold { get; init; }

    /// <summary>The fill as <c>#RRGGBB</c>; absent for none and for white.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fill { get; init; }

    /// <summary><c>left</c>, <c>center</c> or <c>right</c>; absent when the value decides.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Align { get; init; }

    /// <summary>True when a long text wraps.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Wrap { get; init; }

    /// <summary>How many steps the text is indented.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Indent { get; init; }

    /// <summary>True when the cell has a line above it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LineAbove { get; init; }

    /// <summary>True when the cell has a line below it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LineBelow { get; init; }
}
