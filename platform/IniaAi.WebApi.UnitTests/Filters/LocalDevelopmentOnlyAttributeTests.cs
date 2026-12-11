using System.Reflection;
using IniaAi.WebApi.Attributes;
using IniaAi.WebApi.Controllers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApi.UnitTests.Filters;

/// <summary>The report proposal test hook answers 404 on every host but a developer machine, before the report-content gate.</summary>
public sealed class LocalDevelopmentOnlyAttributeTests
{
    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    [InlineData("London")]
    [InlineData("Development")]
    public void OnAnyOtherHost_TheTestHookAnswers404(string environmentName)
    {
        Assert.IsType<NotFoundResult>(ResultOn(environmentName));
    }

    [Fact]
    public void OnADeveloperMachine_TheTestHookGoesOn()
    {
        Assert.Null(ResultOn("LocalDevelopment"));
    }

    [Fact]
    public void TheTestHook_CarriesTheGate_AndItRunsBeforeTheReportContentGate()
    {
        MethodInfo hook = typeof(ReportProposalTestHookController).GetMethod(nameof(ReportProposalTestHookController.SeedProposalSet))!;

        LocalDevelopmentOnlyAttribute gate = hook.GetCustomAttribute<LocalDevelopmentOnlyAttribute>()!;
        Assert.NotNull(hook.GetCustomAttribute<ReportContentAttribute>());
        Assert.Equal(int.MinValue, gate.Order);
    }

    private static IActionResult? ResultOn(string environmentName)
    {
        IWebHostEnvironment environment = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environmentName }).Environment;
        using ServiceProvider provider = new ServiceCollection().AddSingleton(environment).BuildServiceProvider();
        var context = new AuthorizationFilterContext(new ActionContext(new DefaultHttpContext { RequestServices = provider }, new RouteData(), new ActionDescriptor()), []);

        new LocalDevelopmentOnlyAttribute().OnAuthorization(context);

        return context.Result;
    }
}
