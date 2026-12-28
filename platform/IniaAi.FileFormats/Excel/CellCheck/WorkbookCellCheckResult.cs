namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>
/// What the cell check found when it compared Inia's workbook with the original. The workbook passes when
/// <see cref="Refusals"/> is empty; <see cref="Warnings"/> never stop it.
/// </summary>
public sealed record WorkbookCellCheckResult(
    IReadOnlyList<CellCheckFinding> Refusals,
    IReadOnlyList<CellCheckFinding> Warnings,
    IReadOnlyList<ChangedCell> Cells,
    IReadOnlyList<MovedResult> MovedResults)
{
    public bool Passed => Refusals.Count == 0;

    /// <summary>
    /// True when the original workbook itself could not be read or compared. The refusal is then no fault of Inia's
    /// workbook, and editing again does not help.
    /// </summary>
    public bool OriginalUnreadable => Refusals.Any(refusal => refusal.Kind == CellCheckFindingKind.OriginalUnreadable);
}

/// <param name="Part">
/// The package part the finding is about, such as <c>xl/worksheets/sheet1.xml</c>; empty when it is about a whole
/// file or about the list of cells.
/// </param>
/// <param name="Cell">The cell as <c>Sheet!A1</c>, or null when the finding is about a whole part.</param>
public sealed record CellCheckFinding(CellCheckFindingKind Kind, string Part, string? Cell, string Message);

/// <summary>A listed cell whose value or formula changed: both before and after. A value is the text the cell stores.</summary>
public sealed record ChangedCell(string Cell, string? OldValue, string? OldFormula, string? NewValue, string? NewFormula);

/// <summary>A formula cell that was not listed and whose stored result changed.</summary>
public sealed record MovedResult(string Cell, string Formula, string? OldValue, string? NewValue);

public enum CellCheckFindingKind
{
    UnreadablePackage,
    PartAdded,
    PartRemoved,
    PartChanged,
    UnlistedCellChanged,
    CellFormatChanged,
    ListedCellInvalid,
    OutsideReach,
    MissingFunctionPrefix,
    ValueOutsideList,
    TooManyFindings,
    OriginalUnreadable,
    FormulaSettingsChanged,
    CellNotEditable,
    TooManyWarnings,
    CheckFailed,
}
