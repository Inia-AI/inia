using IniaAi.Application.Common.AgentConversations;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Inia's conversations: each analyst's own about a report, which nobody else reads, admins
/// included. An analyst may hold several about one report and continue any of them; every one
/// is kept for the report's life and deleted with it. A message sent while another of the same
/// analyst's about the report is waiting or running is refused, so two analysts can ask about
/// one report at once but one analyst's messages about it never run side by side. At most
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

    /// <summary>The user's conversations about the report of run <paramref name="executionId"/>.</summary>
    public static AgentConversationScope Scope(string organizationId, string userId, string executionId)
    {
        return new AgentConversationScope(organizationId, userId, PURPOSE, executionId);
    }

    public static AgentConversationPolicy Policy(ReportAgentSettings settings)
    {
        return new AgentConversationPolicy(
            EVIDENCE_RETENTION_DAYS,
            MaxRunningTurnsPerUser: null,
            settings.Limits().TurnDeadline)
        {
            EndsWhenIdle = false,
            RefusesWhileBusy = true,
            MaxRunningTurnsPerDeployment = settings.MaxRunningTurnsPerDeployment,
            MaxRunningTurnsPerOrganization = settings.MaxRunningTurnsPerOrganization,
        };
    }
}
