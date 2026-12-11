using IniaAi.Domain.Entities.AgentRuntime;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace IniaAi.Domain.Entities.ReportAgent;

/// <summary>
/// What one message to Inia carries beside the shared turn row: the place in the report the
/// analyst pointed at, the open set of proposals the message adds to, and the citations of Inia's
/// answer resolved to the run's pages. Written
/// before the turn row exists, so it hangs off the conversation and is deleted with it.
/// </summary>
[Index(nameof(ConversationId))]
public class ReportAgentTurn
{
    [Key]
    [StringLength(450)]
    public string TurnId { get; set; } = string.Empty;

    [Required]
    [StringLength(450)]
    public string ConversationId { get; set; } = string.Empty;

    [ForeignKey(nameof(ConversationId))]
    [DeleteBehavior(DeleteBehavior.Cascade)]
    public AgentConversation? Conversation { get; set; }

    /// <summary>The place the message points at, as JSON; null when it points at none.</summary>
    public string? PlaceJson { get; set; }

    /// <summary>
    /// The open <see cref="ReportProposalSet"/> of an earlier request that this message's proposals
    /// join, so one request keeps one Accept; null when the message's proposals form its own set.
    /// </summary>
    [StringLength(450)]
    public string? ProposalSetId { get; set; }

    /// <summary>The answer's citations as JSON, written when the turn completes.</summary>
    public string? CitationsJson { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
