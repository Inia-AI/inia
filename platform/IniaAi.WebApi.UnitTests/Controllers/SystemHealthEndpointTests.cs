using System.Net;
using System.Net.Http.Json;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.WebApi.Services;
using IniaAi.WebApi.Contracts.Responses.Diagnostics;
using IniaAi.WebApi.UnitTests.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace IniaAi.WebApi.UnitTests.Controllers;

/// <summary>
/// The deployment's health report for a signed-in administrator: every health check by name, with its
/// status, description and a failing check's error, in the order the checks are registered. It is the
/// report the readiness endpoint gives only on the API's own host, under a path the load balancers'
/// readiness rules do not block. Anyone else is refused before a check runs.
/// </summary>
public sealed class SystemHealthEndpointTests : IAsyncDisposable
{
    private const string PATH = "api/v1/system-health";
    private const string DATABASE = "UserDataDbContext";
    private const string STORE = "MinIO Storage";

    private int _checksRun;
    private RoleGateHost? _host;

    [Theory]
    [InlineData(Roles.ADMIN)]
    [InlineData(Roles.SUPER_ADMIN)]
    public async Task AnAdministrator_GetsEveryCheck_WithItsStatusDescriptionAndError(string role)
    {
        RoleGateHost host = await StartAsync();

        using HttpResponseMessage response = await host.SendAsync(HttpMethod.Get, PATH, role);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        SystemHealthResponse report = (await response.Content.ReadFromJsonAsync<SystemHealthResponse>(TestContext.Current.CancellationToken))!;
        Assert.Equal(nameof(HealthStatus.Unhealthy), report.Status);
        Assert.Collection(
            report.Checks,
            database =>
            {
                Assert.Equal(DATABASE, database.Name);
                Assert.Equal(nameof(HealthStatus.Healthy), database.Status);
                Assert.Equal("Database is reachable", database.Description);
                Assert.Null(database.Error);
            },
            store =>
            {
                Assert.Equal(STORE, store.Name);
                Assert.Equal(nameof(HealthStatus.Unhealthy), store.Status);
                Assert.Equal("The store did not answer", store.Description);
                Assert.Equal("Connection refused", store.Error);
            });
    }

    [Theory]
    [InlineData(Roles.USER)]
    [InlineData(Roles.WORKFLOW_EDITOR)]
    [InlineData(Roles.OPERATOR)]
    public async Task AnyoneElse_IsRefused_BeforeACheckRuns(string role)
    {
        RoleGateHost host = await StartAsync();

        Assert.Equal(HttpStatusCode.Forbidden, await host.SendAsAsync(HttpMethod.Get, PATH, role));
        Assert.Equal(0, _checksRun);
    }

    [Fact]
    public void ThePath_StaysClearOfTheLoadBalancersReadinessRules()
    {
        Assert.DoesNotContain("readiness", PATH, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<RoleGateHost> StartAsync()
    {
        _host = await RoleGateHost.StartAsync(services => services
            .AddScoped<IRequestContext>(_ => new RequestContext())
            .AddHealthChecks()
            .AddCheck(DATABASE, () =>
            {
                _checksRun++;
                return HealthCheckResult.Healthy("Database is reachable");
            })
            .AddCheck(STORE, () => HealthCheckResult.Unhealthy("The store did not answer", new InvalidOperationException("Connection refused"))));
        return _host;
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }
}
