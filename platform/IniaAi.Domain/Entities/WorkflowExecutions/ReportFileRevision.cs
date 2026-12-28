using IniaAi.Domain.Abstractions;
using IniaAi.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace IniaAi.Domain.Entities.WorkflowExecutions;

/// <summary>
/// One new version of an output workbook of a run: the document it replaced in the run and the
/// document that replaced it, with the Word copy of each when the run made one, what made the
/// version (an accepted set, its Undo or a restore), who and when, and the input cells it changed.
/// The run's first document of the workbook is version 1 and names the workbook across its
/// versions (<see cref="FirstDocumentId"/>); each revision adds the next version. No version is
/// ever deleted: a replaced document stays, taken out of the run. The unique index on the version
/// lets one writer make a version. Each row stands alone: the document ids are not foreign keys,
/// and the rows go only with their run, through the soft-delete cleanup, and with the organization,
/// through the account purge. Deliberately not <c>Entity&lt;T&gt;</c>: a revision is never edited
/// and never soft-deleted.
/// </summary>
[Index(nameof(OrganizationId), nameof(WorkflowExecutionId))]
[Index(nameof(WorkflowExecutionId), nameof(FirstDocumentId), nameof(Version), IsUnique = true)]
public class ReportFileRevision : IOrganizationScoped
{
    public const int MAX_ID_LENGTH = 450;

    [Key]
    [StringLength(MAX_ID_LENGTH)]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string OrganizationId { get; set; } = string.Empty;

    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string WorkflowExecutionId { get; set; } = string.Empty;

    /// <summary>The document class the run filed the workbook under.</summary>
    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string DocumentClass { get; set; } = string.Empty;

    /// <summary>The run's own document of the workbook, its version 1.</summary>
    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string FirstDocumentId { get; set; } = string.Empty;

    /// <summary>The version this revision made current: 2 for the first revision of a workbook, one more for each after.</summary>
    public int Version { get; set; }

    /// <summary>The document that was current until this revision and left the run.</summary>
    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string ReplacedDocumentId { get; set; } = string.Empty;

    /// <summary>The document this revision made current.</summary>
    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string ReplacementDocumentId { get; set; } = string.Empty;

    /// <summary>The Word copy of the replaced document that left the run with it; null when the run made none.</summary>
    [StringLength(MAX_ID_LENGTH)]
    public string? ReplacedWordDocumentId { get; set; }

    /// <summary>The Word copy of the document this revision made current; null when the run made none.</summary>
    [StringLength(MAX_ID_LENGTH)]
    public string? ReplacementWordDocumentId { get; set; }

    public ReportFileRevisionOrigin Origin { get; set; }

    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string UserId { get; set; } = string.Empty;

    /// <summary>The set of Inia's proposals this revision accepted or undid; null for a restore.</summary>
    [StringLength(MAX_ID_LENGTH)]
    public string? ProposalSetId { get; set; }

    /// <summary>The conversation turn that proposed the workbook change; null for a restore.</summary>
    [StringLength(MAX_ID_LENGTH)]
    public string? TurnId { get; set; }

    /// <summary>The analyst's request that led to the accepted set, copied in.</summary>
    public string? Request { get; set; }

    /// <summary>Inia's explanation of the workbook change, copied in.</summary>
    public string? Explanation { get; set; }

    /// <summary>For a restore, the version it made current again; otherwise null.</summary>
    public int? RestoredVersion { get; set; }

    /// <summary>
    /// The input cells this revision changed from the version before, each with its value and
    /// formula before and after, as JSON.
    /// </summary>
    public string? Cells { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
