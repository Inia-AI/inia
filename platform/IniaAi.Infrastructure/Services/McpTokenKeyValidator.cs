using IniaAi.Configuration.Platform;
using IniaAi.Configuration.Security;
using Microsoft.Extensions.Options;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// Startup refuses an MCP token key that is the session key (<c>Jwt:SecretKey</c>): with one key,
/// a token for one purpose could be forged from the other's.
/// </summary>
public sealed class McpTokenKeyValidator : IValidateOptions<AgentRuntimeSettings>
{
    private readonly IOptions<JwtSettings> _jwt;

    public McpTokenKeyValidator(IOptions<JwtSettings> jwt)
    {
        _jwt = jwt;
    }

    public ValidateOptionsResult Validate(string? name, AgentRuntimeSettings options)
    {
        if (options.McpServerUrl is null
            || string.IsNullOrEmpty(options.McpTokenSigningKey)
            || !string.Equals(options.McpTokenSigningKey, _jwt.Value.SecretKey, StringComparison.Ordinal))
        {
            return ValidateOptionsResult.Success;
        }

        return ValidateOptionsResult.Fail(
            $"{AgentRuntimeSettings.SectionName}:{nameof(AgentRuntimeSettings.McpTokenSigningKey)} is the same as "
            + $"{JwtSettings.SectionName}:{nameof(JwtSettings.SecretKey)}. Give the MCP token its own key: generate one with `openssl rand -base64 48`.");
    }
}
