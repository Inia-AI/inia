namespace IniaAi.Domain.Enums;

/// <summary>
/// What wrote a <c>ReportParagraphRevision</c>. Persisted as int, so the enum must only ever be
/// appended to: reordering remaps existing rows.
/// </summary>
public enum ReportParagraphRevisionOrigin
{
    Hand = 0,
    Accept = 1,

    /// <summary>The Undo of an accepted set, which put back the text from before the Accept.</summary>
    Undo = 2,
    Delete = 3,

    /// <summary>A restore from History, which made an earlier version of the paragraph current.</summary>
    Restore = 4,
}
