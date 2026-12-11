namespace IniaAi.WebApi.Contracts.Requests.WorkflowReports;

/// <summary>The analyst makes an earlier version of a paragraph its current text.</summary>
public sealed record RestoreReportParagraphVersionRequest
{
    /// <summary>
    /// The paragraph's base from the report read; when set, the restore is refused if the text
    /// changed since. Null restores without the check.
    /// </summary>
    public string? BaseSha256 { get; init; }
}
