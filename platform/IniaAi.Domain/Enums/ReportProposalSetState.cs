namespace IniaAi.Domain.Enums;

/// <summary>
/// Where a <c>ReportProposalSet</c> stands. Persisted as int, so the enum must only ever be appended
/// to: reordering remaps existing rows.
/// </summary>
public enum ReportProposalSetState
{
    Open = 0,
    Accepted = 1,
    Discarded = 2,
    Stale = 3,
    Restored = 4,
}
