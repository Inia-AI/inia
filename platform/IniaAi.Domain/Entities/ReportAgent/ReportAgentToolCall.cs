using IniaAi.Domain.Abstractions;
using IniaAi.Domain.Entities.AgentRuntime;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace IniaAi.Domain.Entities.ReportAgent;

/// <summary>
/// The audit record of one call Inia made to a platform tool in a report turn: who, which turn,
/// which tool, how it ended and when, and the checked arguments as typed fields. It never holds
/// proposed text, an explanation or a tool's answer. The turn's and the organization's limits are
/// counted from these rows: a call writes its row as <see cref="PENDING"/> before its tool runs,
/// under the organization's lock, and sets its outcome when the tool ends. It hangs off the turn, so it is deleted with the report's
/// conversation, which goes with the report.
/// </summary>
[Index(nameof(TurnId), nameof(Tool))]
[Index(nameof(OrganizationId), nameof(CalledAt))]
public class ReportAgentToolCall : IOrganizationScoped
{
    public const int MAX_ID_LENGTH = 450;
    public const int TOOL_MAX_LENGTH = 64;
    public const int OUTCOME_MAX_LENGTH = 64;
    public const int SHA256_HEX_LENGTH = 64;
    public const int CURRENCY_LENGTH = 3;
    public const int TICKER_MAX_LENGTH = 16;
    public const int KIND_MAX_LENGTH = 32;

    /// <summary>The outcome of a call the tool carried out.</summary>
    public const string OK = "OK";

    /// <summary>
    /// The outcome of a call that holds its place under the limits while its tool runs. The call
    /// replaces it when it ends.
    /// </summary>
    public const string PENDING = "PENDING";

    /// <summary>The outcome of a call whose tool threw, so it ended with no answer.</summary>
    public const string FAILED = "FAILED";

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
    public string ConversationId { get; set; } = string.Empty;

    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string TurnId { get; set; } = string.Empty;

    [ForeignKey(nameof(TurnId))]
    [DeleteBehavior(DeleteBehavior.Cascade)]
    public AgentConversationTurn? Turn { get; set; }

    /// <summary>The analyst whose request the turn answers.</summary>
    [Required]
    [StringLength(MAX_ID_LENGTH)]
    public string UserId { get; set; } = string.Empty;

    [Required]
    [StringLength(TOOL_MAX_LENGTH)]
    public string Tool { get; set; } = string.Empty;

    /// <summary><see cref="OK"/>, <see cref="PENDING"/>, <see cref="FAILED"/>, or the code of the tool error the call returned.</summary>
    [Required]
    [StringLength(OUTCOME_MAX_LENGTH)]
    public string Outcome { get; set; } = string.Empty;

    /// <summary>True when the call repeated an earlier one of the turn exactly, so it wrote nothing.</summary>
    public bool Repeated { get; set; }

    public DateTime CalledAt { get; set; } = DateTime.UtcNow;

    public int DurationMs { get; set; }

    [StringLength(MAX_ID_LENGTH)]
    public string? ParagraphId { get; set; }

    [StringLength(MAX_ID_LENGTH)]
    public string? WorkbookId { get; set; }

    /// <summary>The sha256 of the text the proposal starts from.</summary>
    [StringLength(SHA256_HEX_LENGTH)]
    public string? BaseSha256 { get; set; }

    /// <summary>The sha256 of the call's checked arguments, which tells a repeat from a new call.</summary>
    [StringLength(SHA256_HEX_LENGTH)]
    public string? ArgumentsSha256 { get; set; }

    /// <summary>The proposal the call recorded or returned again.</summary>
    [StringLength(MAX_ID_LENGTH)]
    public string? ProposalItemId { get; set; }

    [StringLength(CURRENCY_LENGTH)]
    public string? FromCurrency { get; set; }

    [StringLength(CURRENCY_LENGTH)]
    public string? ToCurrency { get; set; }

    public DateOnly? RateDate { get; set; }

    [StringLength(TICKER_MAX_LENGTH)]
    public string? Ticker { get; set; }

    [StringLength(KIND_MAX_LENGTH)]
    public string? Kind { get; set; }
}
