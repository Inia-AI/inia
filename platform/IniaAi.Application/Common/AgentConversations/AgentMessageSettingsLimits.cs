using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;

namespace IniaAi.Application.Common.AgentConversations;

public static class AgentMessageSettingsLimits
{
    /// <summary>The limits a consumer's settings set on each of its messages.</summary>
    public static AgentMessageLimits Limits(this AgentMessageSettings settings, int? maxTurns = null)
    {
        return new AgentMessageLimits(
            settings.MaxBudgetUsdPerMessage,
            TimeSpan.FromMinutes(settings.DeadlineMinutesPerMessage),
            TimeSpan.FromSeconds(settings.AdmissionPatienceSeconds),
            settings.Effort)
        {
            MaxTurns = maxTurns,
        };
    }
}
