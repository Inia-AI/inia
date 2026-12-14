namespace IniaAi.Domain.Enums;

/// <summary>
/// What made an open <c>ReportProposalSet</c> stale. Persisted as int, so the enum must only ever
/// be appended to: reordering remaps existing rows.
/// </summary>
public enum ReportProposalStaleReason
{
    HandEdit = 0,
    Restore = 1,
    OtherSet = 2,
    ParagraphChanged = 3,
}
