using System.Text;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using IniaAi.Configuration.Security;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// Mints and checks the token a turn carries to the platform's MCP server
/// (<see cref="PlatformMcpToken"/>), with <see cref="AgentRuntimeSettings.McpTokenSigningKey"/>
/// and the platform issuer. It builds the claims itself and never starts from a user's identity,
/// so no role, email or organization rides along.
/// </summary>
public sealed class PlatformMcpTokens : IPlatformMcpTokens
{
    /// <summary>How far a token's times may be off between the host that minted it and the one checking it.</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    private readonly AgentRuntimeSettings _runtime;
    private readonly string _issuer;
    private readonly TimeProvider _time;

    public PlatformMcpTokens(IOptions<AgentRuntimeSettings> runtime, IOptions<JwtSettings> jwt, TimeProvider time)
    {
        _runtime = runtime.Value;
        _issuer = jwt.Value.Issuer;
        _time = time;
    }

    public string? ServerUrl => _runtime.McpServerUrl;

    public string Mint(PlatformMcpTokenSubject subject, TimeSpan lifetime)
    {
        string audience = _runtime.McpServerUrl
            ?? throw new InvalidOperationException($"{AgentRuntimeSettings.SectionName}:{nameof(AgentRuntimeSettings.McpServerUrl)} is not set, so no MCP token can be minted");
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromMinutes(PlatformMcpToken.MAX_LIFETIME_MINUTES))
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), lifetime, "An MCP token lives more than nothing and at most an hour");
        }

        DateTime now = _time.GetUtcNow().UtcDateTime;
        var descriptor = new SecurityTokenDescriptor
        {
            TokenType = PlatformMcpToken.TYPE,
            Issuer = _issuer,
            Audience = audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.Add(lifetime),
            SigningCredentials = new SigningCredentials(SigningKey(_runtime), SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                [PlatformMcpToken.USER_CLAIM] = subject.UserId,
                [PlatformMcpToken.EXECUTION_CLAIM] = subject.ExecutionId,
                [PlatformMcpToken.CONVERSATION_CLAIM] = subject.ConversationId,
                [PlatformMcpToken.TURN_CLAIM] = subject.TurnId,
                [PlatformMcpToken.PURPOSE_CLAIM] = subject.Purpose,
                [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
            },
        };

        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    /// <summary>
    /// What a token must be to open the MCP route: signed with the MCP key and HS256, typed
    /// <see cref="PlatformMcpToken.TYPE"/>, from the platform issuer, for the server's own address,
    /// unexpired within <see cref="ClockSkew"/>. The route also requires every subject claim.
    /// </summary>
    public static TokenValidationParameters ValidationParameters(AgentRuntimeSettings runtime, string issuer)
    {
        return new TokenValidationParameters
        {
            ValidTypes = [PlatformMcpToken.TYPE],
            ValidIssuer = issuer,
            ValidAudience = runtime.McpServerUrl,
            IssuerSigningKey = SigningKey(runtime),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ClockSkew = ClockSkew,
            NameClaimType = PlatformMcpToken.USER_CLAIM,
        };
    }

    private static SymmetricSecurityKey SigningKey(AgentRuntimeSettings runtime)
    {
        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(runtime.McpTokenSigningKey));
    }
}
