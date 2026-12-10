using IniaAi.WebApi.Attributes;
using System.Reflection;
using IniaAi.Application.Common.Capabilities;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.WebApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApi.UnitTests.Authorization;

internal static class CapabilityGates
{
    /// <summary>The capabilities an endpoint needs, from its own attributes and its controller's.</summary>
    public static string[] Of(Type controller, string? methodName = null)
    {
        IEnumerable<RequiresCapabilityAttribute> gates = controller.GetCustomAttributes<RequiresCapabilityAttribute>(inherit: true);
        if (methodName is not null)
        {
            gates = gates.Concat(ControllerMethods.Get(controller, methodName).GetCustomAttributes<RequiresCapabilityAttribute>(inherit: true));
        }

        return [.. gates.Select(gate => gate.Capability).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The gate's refusal for a request of <paramref name="organizationId"/>; null when it lets the request through.</summary>
    public static async Task<IActionResult?> RunAsync(IOrganizationCapabilities capabilities, string? organizationId, string capability)
    {
        var services = new ServiceCollection().AddSingleton(capabilities).AddSingleton<IRequestContext>(new RequestContext { OrganizationId = organizationId });
        _ = services.AddLogging().AddControllers();
        await using ServiceProvider provider = services.BuildServiceProvider();
        var context = new AuthorizationFilterContext(
            new ActionContext(new DefaultHttpContext { RequestServices = provider }, new RouteData(), new ActionDescriptor()),
            []);

        await ((IAsyncAuthorizationFilter)new RequiresCapabilityAttribute(capability).CreateInstance(provider)).OnAuthorizationAsync(context);
        return context.Result;
    }
}
