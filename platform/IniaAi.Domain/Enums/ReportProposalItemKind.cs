namespace IniaAi.Domain.Enums;

/// <summary>
/// What a <c>ReportProposalItem</c> changes. Persisted as int, so the enum must only ever be appended
/// to: reordering remaps existing rows.
/// </summary>
public enum ReportProposalItemKind
{
    Paragraph = 0,
    Workbook = 1,
}
