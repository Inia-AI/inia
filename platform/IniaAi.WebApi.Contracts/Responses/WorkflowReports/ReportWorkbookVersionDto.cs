namespace IniaAi.WebApi.Contracts.Responses.WorkflowReports;

/// <summary>One version of an output workbook of a run, and what made it.</summary>
public sealed record ReportWorkbookVersionDto
{
    /// <summary>The version's number: 1 is the workbook the run made, and each accepted set, Undo or restore adds one.</summary>
    public int Number { get; init; }

    /// <summary>
    /// What made the version: <c>original</c> (the run), <c>accept</c> (an accepted set of Inia's),
    /// <c>undo</c> (the Undo of one) or <c>restore</c> (a restore of an earlier version).
    /// </summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>The name of the user who made it; null for the run's workbook, or a user no longer found.</summary>
    public string? By { get; init; }

    /// <summary>When it was made, in UTC; for the run's workbook, when the run stored it.</summary>
    public DateTime At { get; init; }

    /// <summary>The version's file, which the file route downloads.</summary>
    public string FileId { get; init; } = string.Empty;

    /// <summary>The version's Word copy, which the file route downloads; null when the run made none.</summary>
    public string? WordFileId { get; init; }

    /// <summary>For an accepted set, the analyst's request to Inia that led to it; otherwise null.</summary>
    public string? Request { get; init; }

    /// <summary>For an accepted set, Inia's explanation of the workbook change; otherwise null.</summary>
    public string? Explanation { get; init; }

    /// <summary>For a restore, the number of the version it made current again; otherwise null.</summary>
    public int? RestoredVersion { get; init; }

    /// <summary>The input cells this version changed from the version before; empty for the run's workbook.</summary>
    public List<ReportWorkbookCellChangeDto> Cells { get; init; } = [];

    /// <summary>True for the workbook's current version, the newest.</summary>
    public bool Current { get; init; }
}

/// <summary>An input cell a workbook version changed, with its value and formula before and after.</summary>
public sealed record ReportWorkbookCellChangeDto
{
    /// <summary>The cell with its sheet, such as <c>Inputs!B7</c>.</summary>
    public string Cell { get; init; } = string.Empty;

    /// <summary>The cell's value in the version before, as stored; null for an empty cell.</summary>
    public string? OldValue { get; init; }

    /// <summary>The cell's formula in the version before; null when it held none.</summary>
    public string? OldFormula { get; init; }

    /// <summary>The cell's value in this version, as stored; null for an empty cell.</summary>
    public string? NewValue { get; init; }

    /// <summary>The cell's formula in this version; null when it holds none.</summary>
    public string? NewFormula { get; init; }

    /// <summary>The value in the version before as the cell showed it, such as 2%; null for an empty cell, and for a version made before the platform kept it.</summary>
    public string? OldShown { get; init; }

    /// <summary>The value in this version as the cell shows it; null as for <see cref="OldShown"/>.</summary>
    public string? NewShown { get; init; }

    /// <summary>The label of the cell's row, such as <c>Revenue growth</c>; null when the row has none, and for a version made before the platform kept it.</summary>
    public string? Row { get; init; }

    /// <summary>The heading of the cell's column, such as <c>FY2026</c>; null as for <see cref="Row"/>.</summary>
    public string? Column { get; init; }
}
