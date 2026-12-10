using IniaAi.Configuration.Platform;
using IniaAi.Core.Services.AgentRuntime;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Startup refuses a daily spend cap below one message's budget, which would refuse every message.
/// With Inia on, it also refuses a model the runtime's allowlist has no form of, naming the
/// setting. With Inia or the runtime off, any model passes: nothing runs on it.
/// </summary>
public sealed class ReportAgentSettingsValidator : IValidateOptions<ReportAgentSettings>
{
    private readonly IOptions<AgentRuntimeSettings> _runtime;

    public ReportAgentSettingsValidator(IOptions<AgentRuntimeSettings> runtime)
    {
        _runtime = runtime;
    }

    public ValidateOptionsResult Validate(string? name, ReportAgentSettings options)
    {
        if (options.DailySpendCapUsd < options.MaxBudgetUsdPerMessage)
        {
            return ValidateOptionsResult.Fail(
                $"{ReportAgentSettings.SECTION_NAME}:{nameof(ReportAgentSettings.DailySpendCapUsd)} is {options.DailySpendCapUsd}, below "
                + $"{ReportAgentSettings.SECTION_NAME}:{nameof(ReportAgentSettings.MaxBudgetUsdPerMessage)} ({options.MaxBudgetUsdPerMessage}), "
                + "so no message could start. Set the daily cap to at least one message's budget.");
        }

        AgentRuntimeSettings runtime = _runtime.Value;
        if (!options.Enabled || !runtime.Enabled || AgentRuntimeModels.RuntimeIdFor(runtime, options.Model) is not null)
        {
            return ValidateOptionsResult.Success;
        }

        return ValidateOptionsResult.Fail(
            $"{ReportAgentSettings.SECTION_NAME}:{nameof(ReportAgentSettings.Model)} is '{options.Model}', which "
            + $"{AgentRuntimeSettings.SectionName}:{nameof(AgentRuntimeSettings.AllowedModels)} does not list in any form. "
            + "Add the model to the runtime's allowlist, or name a model it lists.");
    }
}
