namespace IniaAi.WebApi.Contracts.Responses.Diagnostics;

/// <summary>
/// The deployment's health: its overall status (<c>Healthy</c>, <c>Degraded</c> or <c>Unhealthy</c>) and
/// every health check, in the order the checks are registered.
/// </summary>
public sealed record SystemHealthResponse(string Status, IReadOnlyList<SystemHealthCheck> Checks);

/// <summary>
/// One health check: its name, its status, what it reports, and the error of a check that threw.
/// </summary>
public sealed record SystemHealthCheck(string Name, string Status, string? Description, string? Error);
