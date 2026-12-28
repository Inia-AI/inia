using System.ComponentModel.DataAnnotations;

namespace IniaAi.Configuration.Platform;

/// <summary>
/// Inia, the agent an analyst asks about a completed report, per deployment. Inia is on only when
/// <see cref="Enabled"/> is set and the agent runtime is enabled too
/// (<see cref="AgentRuntimeSettings.Enabled"/>). Inia runs on <see cref="Model"/> at
/// <see cref="Effort"/> alone: the runtime's advanced and basic models and an organization's model
/// overrides never apply to it. Its budget, deadline, admission wait and effort are those of
/// <see cref="AgentMessageSettings"/>.
/// </summary>
public class ReportAgentSettings : AgentMessageSettings
{
    public const string SECTION_NAME = "PlatformSettings:ReportAgent";

    public bool Enabled { get; set; } = false;

    /// <summary>
    /// The model every message runs on. Any provider's id of a model in
    /// <see cref="AgentRuntimeSettings.AllowedModels"/> works: it resolves to the allowlist's form
    /// when a message starts, as an Agent block's model does. With Inia on, startup refuses a model
    /// the allowlist has no form of.
    /// </summary>
    [Required]
    public string Model { get; set; } = AgentRuntimeSettings.DEFAULT_BASIC_MODEL;

    /// <summary>
    /// How many messages may run at once on the deployment, across every organization. A message
    /// over it waits and starts in order when one finishes.
    /// </summary>
    [Range(1, 100)]
    public int MaxRunningTurnsPerDeployment { get; set; } = 4;

    /// <summary>
    /// How many of those messages one organization may run at once, so one busy organization cannot
    /// hold every slot. Its message over it waits and starts in order when one of its own finishes.
    /// </summary>
    [Range(1, 100)]
    public int MaxRunningTurnsPerOrganization { get; set; } = 2;

    /// <summary>
    /// The most one organization's messages may spend in a UTC day. A message starts only while
    /// what the day's settled messages cost, with every waiting or running message counted at
    /// <see cref="AgentMessageSettings.MaxBudgetUsdPerMessage"/>, leaves room for one more. Startup
    /// refuses a value below <see cref="AgentMessageSettings.MaxBudgetUsdPerMessage"/>.
    /// </summary>
    [Range(typeof(decimal), "0.01", "100000")]
    public decimal DailySpendCapUsd { get; set; } = 50m;

    /// <summary>
    /// How often, in milliseconds, the workspace's live steps are read from Inia's trace while a
    /// message runs. Zero falls back to the shared feed's pace (every few seconds).
    /// </summary>
    [Range(0, 60_000)]
    public int LiveStepsIntervalMilliseconds { get; set; } = 1000;

    /// <summary>The most a message stages of the report's documents.</summary>
    [Range(1, 1024)]
    public int MaxDocumentsMegabytesPerMessage { get; set; } = 60;

    /// <summary>
    /// How many previews of a changed workbook the host works out at once, across every organization. Each
    /// reads two whole files into memory. A request over it waits a few seconds for a place, then is
    /// asked to try again.
    /// </summary>
    [Range(1, 20)]
    public int MaxWorkbookPreviewsAtOnce { get; set; } = 2;
}
