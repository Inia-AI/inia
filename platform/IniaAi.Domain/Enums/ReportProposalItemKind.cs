namespace IniaAi.Domain.Enums;

/// <summary>
/// What a <c>ReportProposalItem</c> holds: a change the analyst accepts, or a record the platform
/// keeps with the set, which the analyst never sees. Persisted as int, so the enum must only ever be appended
/// to: reordering remaps existing rows.
/// </summary>
public enum ReportProposalItemKind
{
    Paragraph = 0,
    Workbook = 1,

    /// <summary>
    /// A paragraph taken out of the draft, with the change it had, so the change goes back when the
    /// message that took it out ends unfinished.
    /// </summary>
    RemovedParagraph = 2,

    /// <summary>The figures Inia kept in places the set does not change.</summary>
    KeptFigures = 3,

    /// <summary>
    /// The draft as the platform's last finished check left it, kept from the moment a message gets
    /// another round. What that message wrote beyond it, nobody checked.
    /// </summary>
    CheckedDraft = 4,
}
