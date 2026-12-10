using IniaAi.Application.Common.AgentConversations;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Inia's conversations: one per report, shared by everyone in the report's organization, kept
/// for the report's life and deleted with it. A message sent while another is waiting or running
/// is refused, so two messages of one report never run at once, at most
/// <see cref="ReportAgentSettings.MaxRunningTurnsPerDeployment"/> run on the deployment, and at most
/// <see cref="ReportAgentSettings.MaxRunningTurnsPerOrganization"/> of them for one organization. A
/// user has no cap of their own: a message over either cap waits.
/// </summary>
public static class ReportAgentConversation
{
    /// <summary>The <c>AgentConversation.Purpose</c> of a report conversation, whose subject is the report's run id.</summary>
    public const string PURPOSE = "report";

    /// <summary>
    /// How long a settled message keeps what Inia read (its session bundles, run evidence and
    /// step labels). The conversation itself stays for the report's life.
    /// </summary>
    public const int EVIDENCE_RETENTION_DAYS = 7;

    public static AgentConversationPolicy Policy(ReportAgentSettings settings)
    {
        return new AgentConversationPolicy(
            EVIDENCE_RETENTION_DAYS,
            MaxRunningTurnsPerUser: null,
            settings.Limits().TurnDeadline)
        {
            SharedBySubject = true,
            EndsWhenIdle = false,
            RefusesWhileBusy = true,
            MaxRunningTurnsPerDeployment = settings.MaxRunningTurnsPerDeployment,
            MaxRunningTurnsPerOrganization = settings.MaxRunningTurnsPerOrganization,
        };
    }
}
