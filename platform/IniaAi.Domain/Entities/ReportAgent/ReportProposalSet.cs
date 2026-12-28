using IniaAi.Domain.Abstractions;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace IniaAi.Domain.Entities.ReportAgent;

/// <summary>
/// The changes Inia proposed for one request to a report: one set per turn, which a later turn
/// joins when the analyst asks Inia to update a place it left (<see cref="ReportAgentTurn.ProposalSetId"/>).
/// The analyst accepts or discards the set whole. It hangs off the turn, so it is deleted with the
/// report's conversation, which goes with the report.
/// </summary>
[Index(nameof(TurnId), IsUnique = true)]
[Index(nameof(OrganizationId), nameof(WorkflowExecutionId))]
public class ReportProposalSet : IOrganizationScoped
{
    public const int MAX_ID_LENGTH = 450;
    public const int VERSION_LENGTH = 32;

    [Key]
    [StringLength(MAX_ID_LENGTH)]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string OrganizationId { get; set; } = string.Empty;

    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string WorkflowExecutionId { get; set; } = string.Empty;

    /// <summary>Copied from the turn so a conversation's sets read one table.</summary>
    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string ConversationId { get; set; } = string.Empty;

    /// <summary>The turn whose request opened the set.</summary>
    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string TurnId { get; set; } = string.Empty;

    [ForeignKey(nameof(TurnId))]
    [DeleteBehavior(DeleteBehavior.Cascade)]
    public AgentConversationTurn? Turn { get; set; }

    public ReportProposalSetState State { get; set; } = ReportProposalSetState.Open;

    /// <summary>What made the set stale; null unless <see cref="State"/> is <see cref="ReportProposalSetState.Stale"/>.</summary>
    public ReportProposalStaleReason? StaleReason { get; set; }

    /// <summary>A warning that Accept must confirm, such as a moved rating; null when there is none.</summary>
    public string? HeadlineWarning { get; set; }

    /// <summary>
    /// The sentence the analyst reads when a place of the report still states a figure the set
    /// replaces, or, after its Undo, a figure the Undo replaced; null when none does.
    /// </summary>
    public string? FigureNotice { get; set; }

    /// <summary>
    /// A concurrency token renewed on every write of the set (an item added or replaced, Accept,
    /// Discard, going stale), so a proposal that arrives while the set is decided fails. Accept
    /// names the version the analyst saw.
    /// </summary>
    [ConcurrencyCheck]
    [Required]
    [StringLength(VERSION_LENGTH)]
    public string Version { get; set; } = NewVersion();

    /// <summary>The version the analyst accepted, so the same Accept again succeeds; null until accepted.</summary>
    [StringLength(VERSION_LENGTH)]
    public string? AcceptedVersion { get; set; }

    /// <summary>The user who accepted or discarded the set; null while it is open.</summary>
    [StringLength(MAX_ID_LENGTH)]
    public string? DecidedByUserId { get; set; }

    public DateTime? DecidedAt { get; set; }

    /// <summary>Everything stored with the set: its <see cref="Changes"/> and the platform's own records.</summary>
    public ICollection<ReportProposalItem> Items { get; set; } = [];

    /// <summary>The changes the analyst accepts or discards: the paragraph and workbook items of <see cref="Items"/>.</summary>
    [NotMapped]
    public IEnumerable<ReportProposalItem> Changes => Items.Where(static item => item.Kind is ReportProposalItemKind.Paragraph or ReportProposalItemKind.Workbook);

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }

    public static string NewVersion()
    {
        return Guid.NewGuid().ToString("N");
    }
}
