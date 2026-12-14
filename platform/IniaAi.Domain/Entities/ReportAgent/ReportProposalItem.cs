using IniaAi.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace IniaAi.Domain.Entities.ReportAgent;

/// <summary>
/// One change of a <see cref="ReportProposalSet"/>: the paragraph or workbook it changes, the base
/// it was checked against, the new content and Inia's explanation. A later proposal for the same
/// target in the same set replaces the item.
/// </summary>
[Index(nameof(SetId), nameof(Kind), nameof(TargetId), IsUnique = true)]
public class ReportProposalItem
{
    public const int MAX_ID_LENGTH = 450;
    public const int SHA256_HEX_LENGTH = 64;

    [Key]
    [StringLength(MAX_ID_LENGTH)]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string SetId { get; set; } = string.Empty;

    [ForeignKey(nameof(SetId))]
    [DeleteBehavior(DeleteBehavior.Cascade)]
    public ReportProposalSet? Set { get; set; }

    public ReportProposalItemKind Kind { get; set; } = ReportProposalItemKind.Paragraph;

    /// <summary>The paragraph's id, or the workbook's document id.</summary>
    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string TargetId { get; set; } = string.Empty;

    /// <summary>The SHA-256, in lowercase hex, of the target's content the proposal was checked against.</summary>
    [Required]
    [StringLength(SHA256_HEX_LENGTH)]
    public string BaseSha256 { get; set; } = string.Empty;

    /// <summary>The target's content when the proposal was checked, so the set shows what it replaces.</summary>
    public string? OldContent { get; set; }

    [Required]
    public string NewContent { get; set; } = string.Empty;

    [Required]
    public string Explanation { get; set; } = string.Empty;

    /// <summary>The source of each figure the change adds, as JSON; null when it names none.</summary>
    public string? SourcesJson { get; set; }

    /// <summary>The SHA-256, in lowercase hex, of the checked arguments, so a repeat writes nothing.</summary>
    [Required]
    [StringLength(SHA256_HEX_LENGTH)]
    public string ArgumentsSha256 { get; set; } = string.Empty;

    /// <summary>
    /// The turn that last proposed the change: a message that joins an open set is checked for its
    /// own changes only. Null on an item proposed before the platform recorded it.
    /// </summary>
    [StringLength(MAX_ID_LENGTH)]
    public string? TurnId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
