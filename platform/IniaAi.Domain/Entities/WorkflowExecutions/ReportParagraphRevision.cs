using IniaAi.Domain.Abstractions;
using IniaAi.Domain.Entities.Citations;
using IniaAi.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace IniaAi.Domain.Entities.WorkflowExecutions;

/// <summary>
/// One write to a report paragraph: a hand edit, an accepted set of Inia's, the Undo of one, a
/// restore of an earlier version or a delete, with the paragraph's title, subtitle and content
/// before and after. Each row stands alone: it
/// copies in what it needs and depends on no conversation row, and the paragraph id is not a
/// foreign key, so the history outlives the paragraph. The rows go only with their report: the
/// soft-delete cleanup deletes them when it purges the report's run, the report or the section that
/// held the paragraph, and the account purge with the organization. Deliberately not
/// <c>Entity&lt;T&gt;</c>: a revision is never edited and never soft-deleted.
/// </summary>
[Index(nameof(OrganizationId), nameof(WorkflowExecutionId))]
[Index(nameof(ReportParagraphId))]
public class ReportParagraphRevision : IOrganizationScoped
{
    public const int MAX_ID_LENGTH = 450;
    public const int SHA256_HEX_LENGTH = 64;

    [Key]
    [StringLength(MAX_ID_LENGTH)]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string OrganizationId { get; set; } = string.Empty;

    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string WorkflowExecutionId { get; set; } = string.Empty;

    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string ReportParagraphId { get; set; } = string.Empty;

    public ReportParagraphRevisionOrigin Origin { get; set; }

    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string UserId { get; set; } = string.Empty;

    public string? OldTitle { get; set; }

    public string? NewTitle { get; set; }

    public string? OldSubtitle { get; set; }

    public string? NewSubtitle { get; set; }

    public string? OldContent { get; set; }

    public string? NewContent { get; set; }

    /// <summary>The set of Inia's proposals this write accepted or undid; null for any other write.</summary>
    [StringLength(MAX_ID_LENGTH)]
    public string? ProposalSetId { get; set; }

    /// <summary>The conversation turn that proposed the set; null for a hand edit or a delete.</summary>
    [StringLength(MAX_ID_LENGTH)]
    public string? TurnId { get; set; }

    /// <summary>The analyst's request that led to the set, copied in.</summary>
    public string? Request { get; set; }

    /// <summary>Inia's explanation of the set, copied in.</summary>
    public string? Explanation { get; set; }

    /// <summary>The SHA-256, in lowercase hex, of the set as the analyst saw it when they accepted it.</summary>
    [StringLength(SHA256_HEX_LENGTH)]
    public string? SeenSha256 { get; set; }

    /// <summary>
    /// The source of each figure the set added, as JSON: a citation, a lookup, or the analyst's own
    /// figure with the turn that gave it.
    /// </summary>
    public string? FigureSources { get; set; }

    /// <summary>The version of the paragraph a restore from History made current; null for any other write.</summary>
    public int? RestoredVersion { get; set; }

    /// <summary>
    /// The sentence the analyst reads under a restored version when another place of the report still
    /// states a figure the restore replaced; null for any other write, or when none does.
    /// </summary>
    public string? FigureNotice { get; set; }

    /// <summary>
    /// The numerical citations this write dropped because their markers left the text, so a later
    /// Undo or restore that brings a marker back brings its citation back too.
    /// </summary>
    public List<Citation> DroppedCitations { get; set; } = [];

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
