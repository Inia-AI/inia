using IniaAi.Application;
using IniaAi.Application.Common.Capabilities;
using IniaAi.Configuration.Platform;
using IniaAi.WebApi.UnitTests.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IniaAi.WebApi.UnitTests.Filters;

/// <summary>
/// Where Inia is on, the platform grants Inia in place of Explore and Refine, so every Explore and
/// Refine endpoint answers 403 with the reason and the next step. Where it is off, they go through
/// as before. The gates are built the way MVC builds them, from the endpoints' attributes.
/// </summary>
public class IniaCapabilityGateTests
{
    private const string ORGANIZATION_ID = "org-1";

    public static TheoryData<string> ExploreAndRefineEndpoints()
    {
        return [.. ApiEndpoints.All().Where(endpoint => endpoint.Capabilities.Any(IsExploreOrRefine)).Select(endpoint => endpoint.Route)];
    }

    [Fact]
    public void ExploreAndRefine_GateTheGraphQuestionsAndEveryRefinementEndpoint()
    {
        Assert.Equal(
            [
                "DELETE api/v1/ai/content-refinement/presets/{id}",
                "GET api/v1/ai/content-refinement/presets",
                "GET api/v1/workflow-executions/{runId}/graph/validate/{targetTag}",
                "POST api/v1/ai/content-refinement",
                "POST api/v1/ai/content-refinement/presets",
                "POST api/v1/workflow-executions/{runId}/graph/query",
                "PUT api/v1/ai/content-refinement/presets/{id}",
            ],
            ExploreAndRefineEndpoints().Select(row => (string)row.Data).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ExploreAndRefineEndpoints))]
    public async Task WhereIniaIsOn_TheEndpoint_IsRefusedWith403_AndTheReason(string route)
    {
        IActionResult? result = await GateAsync(route, IniaCapability.On);

        ObjectResult refused = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, refused.StatusCode);
        Assert.Equal(IniaCapability.REFUSAL, Assert.IsType<ProblemDetails>(refused.Value).Detail);
    }

    [Theory]
    [MemberData(nameof(ExploreAndRefineEndpoints))]
    public async Task WhereIniaIsOff_TheEndpoint_GoesThrough(string route)
    {
        Assert.Null(await GateAsync(route, IniaCapability.Off));
    }

    [Fact]
    public async Task WhereIniaIsOn_ThePlatformGrantsInia_AndNeitherExploreNorRefine()
    {
        IReadOnlySet<string> granted = await new EveryCapability(IniaCapability.On).GetAsync(ORGANIZATION_ID, TestContext.Current.CancellationToken);

        Assert.Equal(OrganizationCapabilities.All.Except([OrganizationCapabilities.EXPLORE, OrganizationCapabilities.REFINE]).Append(OrganizationCapabilities.INIA).Order(), granted.Order());
    }

    [Fact]
    public async Task WhereIniaIsOff_ThePlatformGrantsExploreAndRefine_AndNotInia()
    {
        var capabilities = new EveryCapability(IniaCapability.Off);

        Assert.Same(OrganizationCapabilities.All, await capabilities.GetAsync(ORGANIZATION_ID, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(OrganizationCapabilities.INIA, (IReadOnlySet<string>)OrganizationCapabilities.All);
        Assert.Null(await capabilities.RefusalAsync(ORGANIZATION_ID, OrganizationCapabilities.EXPLORE, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public async Task IniaIsOn_OnlyWithItsSettingAndTheAgentRuntimeBothOn(bool reportAgent, bool runtime, bool expected)
    {
        var services = new ServiceCollection();
        _ = services.AddSingleton(Options.Create(new ReportAgentSettings { Enabled = reportAgent }));
        _ = services.AddSingleton(Options.Create(new AgentRuntimeSettings { Enabled = runtime }));
        _ = services.AddSeamDefaults();
        await using Microsoft.Extensions.DependencyInjection.ServiceProvider provider = services.BuildServiceProvider();

        IReadOnlySet<string> granted = await provider.GetRequiredService<IOrganizationCapabilities>().GetAsync(ORGANIZATION_ID, TestContext.Current.CancellationToken);
        Assert.Equal(expected, provider.GetRequiredService<IniaCapability>().IsOn);
        Assert.Equal(expected, granted.Contains(OrganizationCapabilities.INIA));
    }

    private static bool IsExploreOrRefine(string capability)
    {
        return capability is OrganizationCapabilities.EXPLORE or OrganizationCapabilities.REFINE;
    }

    private static Task<IActionResult?> GateAsync(string route, IniaCapability inia)
    {
        ApiEndpoint endpoint = ApiEndpoints.All().Single(endpoint => endpoint.Route == route);
        return CapabilityGates.RunAsync(new EveryCapability(inia), ORGANIZATION_ID, endpoint.Capabilities.Single(IsExploreOrRefine));
    }
}
