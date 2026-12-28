namespace IniaAi.Domain.Enums;

/// <summary>
/// What made a new version of a run's output workbook (<c>ReportFileRevision</c>). Persisted as
/// int, so the enum must only ever be appended to: reordering remaps existing rows.
/// </summary>
public enum ReportFileRevisionOrigin
{
    /// <summary>An accepted set of Inia's that changed the workbook.</summary>
    Accept = 0,

    /// <summary>The Undo of an accepted set, which made the version before the Accept current again.</summary>
    Undo = 1,

    /// <summary>A restore, which made an earlier version of the workbook current again.</summary>
    Restore = 2,
}
