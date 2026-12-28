namespace IniaAi.FileFormats.Excel.Preview;

/// <summary>
/// A read-only picture of the sheets around the cells that differ between two copies of a workbook, as the later copy
/// shows them. It is a window and not the workbook: what it leaves out is counted.
/// </summary>
/// <param name="Sheets">Every worksheet in the workbook's order. One with no difference, or past the limits, has no rows.</param>
/// <param name="Styles">The looks the cells name by their place in this list.</param>
public sealed record WorkbookPreview(IReadOnlyList<PreviewSheet> Sheets, IReadOnlyList<PreviewStyle> Styles);

public sealed record PreviewSheet(string Name)
{
    public bool Hidden { get; init; }

    public bool RightToLeft { get; init; }

    /// <summary>How many input cells differ on the whole sheet.</summary>
    public int Edited { get; init; }

    /// <summary>How many results differ on the whole sheet.</summary>
    public int Moved { get; init; }

    /// <summary>How many results on the whole sheet may have moved or not: the earlier copy stores none, and the check of the change does not list every move.</summary>
    public int Unknown { get; init; }

    /// <summary>How many of <see cref="Rows"/> stay in place while the sheet scrolls.</summary>
    public int FrozenRows { get; init; }

    public int FrozenColumns { get; init; }

    public IReadOnlyList<PreviewColumn> Columns { get; init; } = [];

    public IReadOnlyList<PreviewRow> Rows { get; init; } = [];

    /// <summary>The merged ranges the window touches, such as <c>A1:D1</c>.</summary>
    public IReadOnlyList<string> Merges { get; init; } = [];

    /// <summary>The rows left out, up to the last one that holds something.</summary>
    public IReadOnlyList<PreviewGap> RowGaps { get; init; } = [];

    public IReadOnlyList<PreviewGap> ColumnGaps { get; init; } = [];
}

/// <param name="Width">In characters, as the workbook states it.</param>
public sealed record PreviewColumn(int Index, double Width, bool Hidden);

public sealed record PreviewRow(int Index, bool Hidden, IReadOnlyList<PreviewCell> Cells);

public enum PreviewMark
{
    /// <summary>An input that differs: a value, a text, or a formula.</summary>
    Edited,

    /// <summary>A formula that is the same and gives another result.</summary>
    Moved,
}

public sealed record PreviewCell(int Column)
{
    /// <summary>The value as the cell shows it; null when the cell is empty.</summary>
    public string? Shown { get; init; }

    public string? Formula { get; init; }

    public PreviewMark? Mark { get; init; }

    /// <summary>On a marked cell, the value before as the cell showed it; null when it was empty.</summary>
    public string? WasShown { get; init; }

    /// <summary>On an edited cell, the formula before; null when it held none. A moved result keeps its formula.</summary>
    public string? WasFormula { get; init; }

    public bool IsNumber { get; init; }

    /// <summary>The place of the cell's look in <see cref="WorkbookPreview.Styles"/>; null for a plain cell.</summary>
    public int? Style { get; init; }
}

/// <summary>Rows or columns left out, with the differing cells on them.</summary>
/// <param name="Hidden">True when the workbook itself hides every one of them.</param>
public sealed record PreviewGap(int First, int Last, int Edited, int Moved, bool Hidden);

/// <param name="Fill">As <c>#RRGGBB</c>; null for none and for white.</param>
/// <param name="Align"><c>left</c>, <c>center</c> or <c>right</c>; null when the value decides.</param>
public sealed record PreviewStyle(bool Bold, string? Fill, string? Align, bool Wrap, int Indent, bool LineAbove, bool LineBelow);

/// <summary>What is known of the change besides the two files.</summary>
/// <param name="Cells">Cells the window must hold when it can, the most important first, each as <c>Sheet!A1</c> or <c>'Sheet name'!A1</c>.</param>
/// <param name="ShownBefore">
/// What the cells the change touches showed before, by cell: each formula in it moved, and its value here goes before the
/// one the earlier copy stores, which may be out of date.
/// </param>
/// <param name="ListsEveryMove">
/// True when <paramref name="ShownBefore"/> holds every result the change moved. A result it leaves out did not move then,
/// though the copies may store different values for it, as the days since a date do when a day has passed.
/// </param>
public sealed record PreviewFocus(IReadOnlyList<string> Cells, IReadOnlyDictionary<string, string?> ShownBefore, bool ListsEveryMove = false)
{
    public static PreviewFocus None { get; } = new([], new Dictionary<string, string?>());
}
