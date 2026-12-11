using IniaAi.WebApi.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace IniaAi.WebApi.Attributes;

/// <summary>
/// The endpoint is served only on a developer machine (<see cref="IWebHostEnvironmentExtensions.IsLocalDevelopment"/>),
/// the same gate as the API documentation; every other host answers 404. It runs before every other
/// authorization filter of the endpoint, so no other check answers first.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class LocalDevelopmentOnlyAttribute : Attribute, IAuthorizationFilter, IOrderedFilter
{
    /// <inheritdoc />
    public int Order => int.MinValue;

    /// <inheritdoc />
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (!context.HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsLocalDevelopment())
        {
            context.Result = new NotFoundResult();
        }
    }
}
