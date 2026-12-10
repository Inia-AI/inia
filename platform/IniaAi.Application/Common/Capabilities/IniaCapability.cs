using System.Collections.Frozen;
using IniaAi.Configuration.Platform;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.Common.Capabilities;

/// <summary>
/// Where Inia is on (<see cref="ReportAgentSettings.Enabled"/> and the agent runtime both on), every
/// organization gets <see cref="OrganizationCapabilities.INIA"/> in place of
/// <see cref="OrganizationCapabilities.EXPLORE"/> and <see cref="OrganizationCapabilities.REFINE"/>,
/// and a request for either is refused with <see cref="REFUSAL"/>. Every
/// <see cref="IOrganizationCapabilities"/> applies this rule.
/// </summary>
public sealed class IniaCapability
{
    public const string REFUSAL = "Inia now answers questions about a report and proposes changes to it, in place of Explore and Refine. Open the report and ask Inia.";

    public static readonly IniaCapability Off = new(isOn: false);

    public static readonly IniaCapability On = new(isOn: true);

    public IniaCapability(IOptions<ReportAgentSettings> report, IOptions<AgentRuntimeSettings> runtime)
        : this(report.Value.Enabled && runtime.Value.Enabled)
    {
    }

    private IniaCapability(bool isOn)
    {
        IsOn = isOn;
    }

    public bool IsOn { get; }

    /// <summary>What the platform grants every organization.</summary>
    public FrozenSet<string> Granted => IsOn ? OrganizationCapabilities.AllWithInia : OrganizationCapabilities.All;

    /// <summary>Why the capability is missing when Inia took its place; null otherwise.</summary>
    public string? RefusalFor(string capability)
    {
        return IsOn && OrganizationCapabilities.ReplacedByInia.Contains(capability) ? REFUSAL : null;
    }
}
