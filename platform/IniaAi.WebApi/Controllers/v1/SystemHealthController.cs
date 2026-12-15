using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.WebApi.Contracts.Responses.Diagnostics;
using IniaAi.WebApi.Controllers.v1.Base;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace IniaAi.WebApi.Controllers.v1;

/// <summary>
/// The deployment's health report for its administrators. The readiness endpoint writes the same checks only
/// for a caller on the API's own host, and the load balancers block it from outside, so the Health screen of
/// the analyst app reads this signed-in path instead. The path must not name readiness, which the Azure
/// gateway's rule matches as any path segment.
/// </summary>
[Route("api/v{version:apiVersion}/system-health")]
public class SystemHealthController : ApiController
{
    private readonly HealthCheckService _healthChecks;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemHealthController"/> class.
    /// </summary>
    /// <param name="requestContext">The request context containing organization and user information.</param>
    /// <param name="healthChecks">The deployment's registered health checks.</param>
    public SystemHealthController(IRequestContext requestContext, HealthCheckService healthChecks)
        : base(requestContext)
    {
        _healthChecks = healthChecks;
    }

    /// <summary>
    /// Runs every health check of the deployment and answers its overall status and each check's name,
    /// status, description and error.
    /// </summary>
    /// <param name="cancellationToken">Cancels the checks.</param>
    /// <response code="200">The checks ran; the body holds the report, whatever the overall status.</response>
    /// <response code="401">Authentication is required to access this resource.</response>
    /// <response code="403">The caller is not an Admin or SuperAdmin.</response>
    [HttpGet]
    [Authorize(Roles = Roles.ADMIN_ROLES)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(SystemHealthResponse))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<SystemHealthResponse>> GetSystemHealth(CancellationToken cancellationToken)
    {
        HealthReport report = await _healthChecks.CheckHealthAsync(cancellationToken);
        return Ok(new SystemHealthResponse(
            report.Status.ToString(),
            [.. report.Entries.Select(entry => new SystemHealthCheck(
                entry.Key,
                entry.Value.Status.ToString(),
                entry.Value.Description,
                entry.Value.Exception?.Message))]));
    }
}
