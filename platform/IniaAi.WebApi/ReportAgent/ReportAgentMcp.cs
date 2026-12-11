using System.Security.Claims;
using System.Text.Json;
using ErrorOr;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using IniaAi.Configuration.Security;
using IniaAi.Infrastructure.Services;
using IniaAi.WebApi.Attributes;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Http.Features;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace IniaAi.WebApi.ReportAgent;

/// <summary>
/// The platform's MCP server for Inia, at <see cref="ROUTE"/>: Streamable HTTP, POST only,
/// stateless, out of Swagger and CORS. It opens only to a turn's own token
/// (<see cref="PlatformMcpToken"/>) through the <see cref="SCHEME"/> scheme, which nothing else
/// uses, and that token opens no other route: every other route reads the default scheme, which
/// refuses it. A request with an <c>Origin</c> header is refused with 403, a body over
/// <see cref="ReportAgentToolLimits.REQUEST_BODY_BYTES"/> with 413. Each call is checked, limited
/// and audited by <see cref="ReportAgentToolCalls"/>. Mapped only when the deployment names the
/// server (<see cref="AgentRuntimeSettings.McpServerUrl"/>) and the runtime is on.
/// </summary>
public static class ReportAgentMcp
{
    /// <summary>The route's path.</summary>
    public const string ROUTE = "/mcp/report-agent";

    /// <summary>The authentication scheme that reads a turn's token, on this route only.</summary>
    public const string SCHEME = "ReportAgentMcp";

    /// <summary>The route's policy: a token the <see cref="SCHEME"/> scheme accepts.</summary>
    public const string POLICY = "ReportAgentMcp";

    private const string SERVER_NAME = "inia-platform";
    private const string SERVER_VERSION = "1.0.0";
    private const string ORIGIN_HEADER = "Origin";

    /// <summary>Registers the scheme, the policy and the MCP server when the deployment names the server.</summary>
    public static IServiceCollection AddReportAgentMcp(this IServiceCollection services, IConfiguration configuration)
    {
        AgentRuntimeSettings runtime = configuration.GetSection(AgentRuntimeSettings.SectionName).Get<AgentRuntimeSettings>() ?? new AgentRuntimeSettings();
        if (!IsServed(runtime))
        {
            return services;
        }

        string issuer = configuration.GetSection(JwtSettings.SectionName).Get<JwtSettings>()?.Issuer ?? string.Empty;
        _ = services.AddAuthentication().AddJwtBearer(SCHEME, options =>
        {
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = PlatformMcpTokens.ValidationParameters(runtime, issuer);
            options.Events = new JwtBearerEvents { OnTokenValidated = RequireSubject };
        });
        _ = services.AddAuthorizationBuilder().AddPolicy(POLICY, policy => policy.AddAuthenticationSchemes(SCHEME).RequireAuthenticatedUser());

        _ = services.AddMcpServer(options => options.ServerInfo = new Implementation { Name = SERVER_NAME, Version = SERVER_VERSION })
            .WithHttpTransport(options => options.Stateless = true)
            .WithListToolsHandler(ListToolsAsync)
            .WithCallToolHandler(CallToolAsync);
        return services;
    }

    /// <summary>Refuses an <c>Origin</c> header and any method but POST, and bounds the body, on the MCP route only.</summary>
    public static IApplicationBuilder UseReportAgentMcpGuard(this IApplicationBuilder app)
    {
        return app.Use(static async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<RouteMarker>() is null)
            {
                await next(context);
                return;
            }

            if (context.Request.Headers.ContainsKey(ORIGIN_HEADER))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            if (!HttpMethods.IsPost(context.Request.Method))
            {
                context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
                context.Response.Headers.Allow = HttpMethods.Post;
                return;
            }

            if (context.Request.ContentLength > ReportAgentToolLimits.REQUEST_BODY_BYTES)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            {
                size.MaxRequestBodySize = ReportAgentToolLimits.REQUEST_BODY_BYTES;
            }

            await next(context);
        });
    }

    /// <summary>Maps the route when <see cref="AddReportAgentMcp"/> registered the server.</summary>
    public static IEndpointRouteBuilder MapReportAgentMcp(this IEndpointRouteBuilder endpoints)
    {
        AgentRuntimeSettings runtime = endpoints.ServiceProvider.GetRequiredService<IConfiguration>()
            .GetSection(AgentRuntimeSettings.SectionName).Get<AgentRuntimeSettings>() ?? new AgentRuntimeSettings();
        if (!IsServed(runtime))
        {
            return endpoints;
        }

        _ = endpoints.MapMcp(ROUTE)
            .RequireAuthorization(POLICY)
            .WithMetadata(new TenantOptionalAttribute(), new DisableCorsAttribute(), new RouteMarker())
            .ExcludeFromDescription();
        return endpoints;
    }

    private static bool IsServed(AgentRuntimeSettings runtime)
    {
        return runtime.Enabled && runtime.McpServerUrl is not null;
    }

    /// <summary>A token without every subject claim, or for another purpose, is refused with 401.</summary>
    private static Task RequireSubject(TokenValidatedContext context)
    {
        ClaimsPrincipal? principal = context.Principal;
        bool complete = principal is not null
            && PlatformMcpToken.SubjectClaims.All(claim => !string.IsNullOrWhiteSpace(principal.FindFirstValue(claim)))
            && principal.FindFirstValue(PlatformMcpToken.PURPOSE_CLAIM) == ReportAgentConversation.PURPOSE;
        if (!complete)
        {
            context.Fail("The token does not name a report turn.");
        }

        return Task.CompletedTask;
    }

    private static ValueTask<ListToolsResult> ListToolsAsync(RequestContext<ListToolsRequestParams> request, CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(new ListToolsResult
        {
            Tools = [.. ReportAgentToolCalls.Listed.Select(static tool => new Tool
            {
                Name = tool.Name,
                Title = tool.Title,
                Description = tool.Description,
                InputSchema = JsonSerializer.SerializeToElement(tool.InputSchema),
                Annotations = new ToolAnnotations
                {
                    Title = tool.Title,
                    ReadOnlyHint = tool.Annotations.ReadOnly,
                    DestructiveHint = tool.Annotations.Destructive,
                    IdempotentHint = tool.Annotations.Idempotent,
                    OpenWorldHint = tool.Annotations.OpenWorld,
                },
            })],
        });
    }

    private static async ValueTask<CallToolResult> CallToolAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        ClaimsPrincipal user = request.User ?? throw new McpProtocolException("The call carries no checked token.", McpErrorCode.InvalidRequest);
        CallToolRequestParams call = request.Params ?? throw new McpProtocolException("The call names no tool.", McpErrorCode.InvalidParams);
        IServiceProvider services = request.Services ?? throw new InvalidOperationException("The MCP request has no services.");
        var caller = new ReportAgentToolCaller(
            ClaimOf(user, PlatformMcpToken.USER_CLAIM),
            ClaimOf(user, PlatformMcpToken.EXECUTION_CLAIM),
            ClaimOf(user, PlatformMcpToken.CONVERSATION_CLAIM),
            ClaimOf(user, PlatformMcpToken.TURN_CLAIM),
            ClaimOf(user, PlatformMcpToken.PURPOSE_CLAIM));
        JsonElement? arguments = call.Arguments is null ? null : JsonSerializer.SerializeToElement(call.Arguments);

        ReportAgentToolCalls calls = services.GetRequiredService<ReportAgentToolCalls>();
        ErrorOr<ReportAgentToolAnswer> answered = await calls.CallAsync(caller, call.Name, arguments, cancellationToken);
        if (answered.IsError)
        {
            throw new McpProtocolException(answered.FirstError.Description, McpErrorCode.InvalidParams);
        }

        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = answered.Value.Text }],
            IsError = answered.Value.IsError,
        };
    }

    /// <summary>A subject claim, which <see cref="RequireSubject"/> made sure the token holds.</summary>
    private static string ClaimOf(ClaimsPrincipal user, string claim)
    {
        return user.FindFirstValue(claim) ?? throw new McpProtocolException("The token does not name a report turn.", McpErrorCode.InvalidRequest);
    }

    /// <summary>Marks the MCP route's endpoints for <see cref="UseReportAgentMcpGuard"/>.</summary>
    private sealed class RouteMarker;
}
