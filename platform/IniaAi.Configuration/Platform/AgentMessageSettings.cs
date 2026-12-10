using System.ComponentModel.DataAnnotations;

namespace IniaAi.Configuration.Platform;

/// <summary>
/// The limits every message to a conversational agent runs under, per deployment. The budget and
/// the deadline are held under the runtime's ceilings when the runtime publishes them, so a
/// deployment with a lower ceiling never sees a refused start.
/// </summary>
public abstract class AgentMessageSettings
{
    /// <summary>The most one message may spend, its rounds included.</summary>
    [Range(typeof(decimal), "0.01", "1000")]
    public decimal MaxBudgetUsdPerMessage { get; set; } = 3m;

    [Range(1, 240)]
    public int DeadlineMinutesPerMessage { get; set; } = 10;

    /// <summary>How long a message waits for a free runtime slot before it fails.</summary>
    [Range(0, 3600)]
    public int AdmissionPatienceSeconds { get; set; } = 120;

    /// <summary>The reasoning effort every message runs at.</summary>
    [Required]
    public string Effort { get; set; } = "medium";
}
