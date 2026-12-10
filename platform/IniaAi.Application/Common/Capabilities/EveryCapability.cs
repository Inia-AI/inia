namespace IniaAi.Application.Common.Capabilities;

/// <summary>Every organization gets what the platform grants (<see cref="IniaCapability.Granted"/>).</summary>
public sealed class EveryCapability : IOrganizationCapabilities
{
    private readonly IniaCapability _inia;

    public EveryCapability(IniaCapability inia)
    {
        _inia = inia;
    }

    public ValueTask<IReadOnlySet<string>> GetAsync(string organizationId, CancellationToken cancellationToken)
    {
        return ValueTask.FromResult<IReadOnlySet<string>>(_inia.Granted);
    }

    public ValueTask<string?> RefusalAsync(string organizationId, string capability, CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(_inia.RefusalFor(capability));
    }
}
