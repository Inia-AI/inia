using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IniaAi.Infrastructure.Tests;

/// <summary>
/// Inia's settings as a deployment binds them: their defaults, and the startup check that refuses
/// a model the runtime's allowlist has no form of, only while Inia is on.
/// </summary>
public class ReportAgentSettingsTests
{
    private const string BEDROCK_SONNET = "us.anthropic.claude-sonnet-5-5";
    private const string BEDROCK_OPUS = "us.anthropic.claude-opus-5-5";
    private const string UNLISTED_MODEL = "claude-haiku-5-5";

    [Fact]
    public void Defaults_AreOff_WithIniasOwnModelAndLimits()
    {
        ReportAgentSettings settings = Bind(reportAgentEnabled: null, model: null, BEDROCK_SONNET);

        Assert.False(settings.Enabled);
        Assert.Equal(AgentRuntimeSettings.DEFAULT_BASIC_MODEL, settings.Model);
        Assert.Equal("medium", settings.Effort);
        Assert.Equal(3m, settings.MaxBudgetUsdPerMessage);
        Assert.Equal(10, settings.DeadlineMinutesPerMessage);
        Assert.Equal(4, settings.MaxRunningTurnsPerDeployment);
        Assert.Equal(2, settings.MaxRunningTurnsPerOrganization);
        Assert.Equal(50m, settings.DailySpendCapUsd);
        Assert.Equal(60, settings.MaxDocumentsMegabytesPerMessage);
        Assert.Equal(2, settings.MaxWorkbookPreviewsAtOnce);
        Assert.Equal(120, settings.AdmissionPatienceSeconds);
    }

    [Fact]
    public void Policy_NeverEndsIdle_RefusesWhileBusy_AndCapsTheDeployment()
    {
        AgentConversationPolicy policy = ReportAgentConversation.Policy(new ReportAgentSettings());

        Assert.False(policy.EndsWhenIdle);
        Assert.True(policy.RefusesWhileBusy);
        Assert.Equal(4, policy.MaxRunningTurnsPerDeployment);
        Assert.Equal(2, policy.MaxRunningTurnsPerOrganization);
        Assert.Null(policy.MaxRunningTurnsPerUser);
        Assert.Equal(TimeSpan.FromMinutes(12), policy.TurnDeadline);
    }

    [Fact]
    public void Enabled_AModelOutsideTheAllowlist_RefusesStartupNamingTheSetting()
    {
        OptionsValidationException refused = Assert.Throws<OptionsValidationException>(
            () => Bind(reportAgentEnabled: true, model: UNLISTED_MODEL, BEDROCK_SONNET));

        Assert.Contains($"{ReportAgentSettings.SECTION_NAME}:{nameof(ReportAgentSettings.Model)}", refused.Message);
        Assert.Contains(UNLISTED_MODEL, refused.Message);
    }

    [Fact]
    public void Disabled_AModelOutsideTheAllowlist_Starts()
    {
        ReportAgentSettings settings = Bind(reportAgentEnabled: false, model: UNLISTED_MODEL, BEDROCK_SONNET);

        Assert.Equal(UNLISTED_MODEL, settings.Model);
    }

    [Fact]
    public void Enabled_TheDefaultModelStarts_WhenTheAllowlistHoldsItInTheRegionsForm()
    {
        ReportAgentSettings settings = Bind(reportAgentEnabled: true, model: null, BEDROCK_OPUS, BEDROCK_SONNET);

        Assert.Equal(AgentRuntimeSettings.DEFAULT_BASIC_MODEL, settings.Model);
    }

    [Fact]
    public void ADailySpendCapBelowOneMessagesBudget_RefusesStartupNamingBothSettings()
    {
        OptionsValidationException refused = Assert.Throws<OptionsValidationException>(
            () => Bind(reportAgentEnabled: false, model: null, extra: new() { [$"{ReportAgentSettings.SECTION_NAME}:{nameof(ReportAgentSettings.DailySpendCapUsd)}"] = "2.99" }));

        Assert.Contains(nameof(ReportAgentSettings.DailySpendCapUsd), refused.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(ReportAgentSettings.MaxBudgetUsdPerMessage), refused.Message, StringComparison.Ordinal);
    }

    private static ReportAgentSettings Bind(bool? reportAgentEnabled, string? model, params string[] allowedModels)
    {
        return Bind(reportAgentEnabled, model, extra: [], allowedModels);
    }

    private static ReportAgentSettings Bind(bool? reportAgentEnabled, string? model, Dictionary<string, string?> extra, params string[] allowedModels)
    {
        var values = new Dictionary<string, string?>(extra)
        {
            [$"{AgentRuntimeSettings.SectionName}:{nameof(AgentRuntimeSettings.Enabled)}"] = "true",
            [$"{AgentRuntimeSettings.SectionName}:{nameof(AgentRuntimeSettings.AuthToken)}"] = "configured-elsewhere",
        };
        for (int index = 0; index < allowedModels.Length; index++)
        {
            values[$"{AgentRuntimeSettings.SectionName}:{nameof(AgentRuntimeSettings.AllowedModels)}:{index}"] = allowedModels[index];
        }

        if (reportAgentEnabled is bool enabled)
        {
            values[$"{ReportAgentSettings.SECTION_NAME}:{nameof(ReportAgentSettings.Enabled)}"] = enabled.ToString();
        }

        if (model is not null)
        {
            values[$"{ReportAgentSettings.SECTION_NAME}:{nameof(ReportAgentSettings.Model)}"] = model;
        }

        var services = new ServiceCollection();
        _ = services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        _ = services.AddAgentRuntimeClient(new AgentRuntimeSettings { Enabled = false }, modelProvider: null);
        using ServiceProvider provider = services.BuildServiceProvider();

        return provider.GetRequiredService<IOptions<ReportAgentSettings>>().Value;
    }
}
