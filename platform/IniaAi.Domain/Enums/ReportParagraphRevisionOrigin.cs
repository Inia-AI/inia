namespace IniaAi.Domain.Enums;

/// <summary>
/// What wrote a <c>ReportParagraphRevision</c>. Persisted as int, so the enum must only ever be
/// appended to: reordering remaps existing rows.
/// </summary>
public enum ReportParagraphRevisionOrigin
{
    Hand = 0,
    Accept = 1,
    Restore = 2,
    Delete = 3,
}
