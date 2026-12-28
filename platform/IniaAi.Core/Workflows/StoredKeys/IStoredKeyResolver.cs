namespace IniaAi.Core.Workflows.StoredKeys;

public interface IStoredKeyResolver
{
    /// <summary>
    /// The value of the organization's stored key. When the organization has none by that name, the
    /// deployment's own value for it, or null when the deployment sets none.
    /// </summary>
    Task<string?> ResolveAsync(string organizationId, string name, CancellationToken cancellationToken);

    /// <summary>
    /// The value of the organization's own stored key, or null when it has none by that name. It
    /// never falls back to the deployment's value, so a caller that spends on the organization's
    /// behalf never spends the deployment's key.
    /// </summary>
    Task<string?> ResolveOwnAsync(string organizationId, string name, CancellationToken cancellationToken);
}
