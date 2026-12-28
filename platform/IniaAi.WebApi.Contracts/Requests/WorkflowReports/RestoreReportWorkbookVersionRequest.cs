namespace IniaAi.WebApi.Contracts.Requests.WorkflowReports;

/// <summary>The analyst makes an earlier version of an output workbook current again.</summary>
public sealed record RestoreReportWorkbookVersionRequest
{
    /// <summary>
    /// The number of the version the analyst saw as current; when set, the restore is refused if
    /// the workbook got a newer version since. Null restores without the check.
    /// </summary>
    public int? CurrentVersion { get; init; }
}
