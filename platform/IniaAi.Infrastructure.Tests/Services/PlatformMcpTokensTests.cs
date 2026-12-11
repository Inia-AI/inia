using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using IniaAi.Configuration.Security;
using IniaAi.Infrastructure.Services;
using Microsoft.Extensions.Options;
using IniaAi.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace IniaAi.Infrastructure.Tests.Services;

/// <summary>
/// The token a turn carries to the MCP server: only the listed claims, its own type, audience and
/// key, at most an hour; and the route's checks refuse any other key, audience, type or an expired one.
/// </summary>
public sealed class PlatformMcpTokensTests
{
    private const string SERVER_URL = "http://api:80/mcp/report-agent";
    private const string MCP_KEY = "mcp-token-signing-key-that-is-long-enough-for-hs256";
    private const string SESSION_KEY = "session-signing-key-that-is-long-enough-for-hs256!!";
    private const string ISSUER = "https://test-issuer.inia.ai";

    private static readonly PlatformMcpTokenSubject _subject = new("user-1", "exec-1", "conv-1", "turn-1", "report");
    private static readonly string[] _registered = ["iss", "aud", "iat", "nbf", "exp", "jti"];

    private readonly SettableClock _time = new(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public void AToken_HoldsOnlyTheListedClaims_ItsType_AndItsAudience()
    {
        JsonWebToken token = new(Tokens().Mint(_subject, TimeSpan.FromMinutes(17)));

        Assert.Equal(PlatformMcpToken.TYPE, token.Typ);
        Assert.Equal("HS256", token.Alg);
        Assert.Equal([SERVER_URL], token.Audiences);
        Assert.Equal(ISSUER, token.Issuer);
        Assert.Equal(
            [.. PlatformMcpToken.SubjectClaims.Concat(_registered).Order(StringComparer.Ordinal)],
            [.. token.Claims.Select(static claim => claim.Type).Order(StringComparer.Ordinal)]);
        Assert.Equal(
            ("user-1", "exec-1", "conv-1", "turn-1", "report"),
            (token.GetClaim(PlatformMcpToken.USER_CLAIM).Value, token.GetClaim(PlatformMcpToken.EXECUTION_CLAIM).Value,
                token.GetClaim(PlatformMcpToken.CONVERSATION_CLAIM).Value, token.GetClaim(PlatformMcpToken.TURN_CLAIM).Value,
                token.GetClaim(PlatformMcpToken.PURPOSE_CLAIM).Value));
        Assert.Equal(_time.GetUtcNow().UtcDateTime.AddMinutes(17), token.ValidTo);
    }

    [Theory]
    [InlineData(10, 15)]
    [InlineData(55, 60)]
    [InlineData(240, 60)]
    public void ALifetime_IsTheTurnDeadlinePlusFiveMinutes_AtMostAnHour(int deadlineMinutes, int lifetimeMinutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(lifetimeMinutes), PlatformMcpToken.LifetimeFor(TimeSpan.FromMinutes(deadlineMinutes)));
        Assert.Equal(TimeSpan.FromMinutes(60), PlatformMcpToken.LifetimeFor(null));
    }

    [Fact]
    public void ALifetimeOverAnHour_IsRefused()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => Tokens().Mint(_subject, TimeSpan.FromMinutes(61)));
    }

    [Fact]
    public async Task AFreshToken_PassesTheRoutesChecks()
    {
        TokenValidationResult result = await ValidateAsync(Tokens().Mint(_subject, TimeSpan.FromMinutes(15)));

        Assert.True(result.IsValid, result.Exception?.Message);
    }

    [Fact]
    public async Task ATokenSignedWithAnotherKey_ForAnotherAudience_OrExpired_IsRefused()
    {
        string otherKey = Tokens(key: SESSION_KEY).Mint(_subject, TimeSpan.FromMinutes(15));
        string otherAudience = Tokens(serverUrl: "https://elsewhere.example/mcp/report-agent").Mint(_subject, TimeSpan.FromMinutes(15));
        string expiring = Tokens().Mint(_subject, TimeSpan.FromMinutes(1));

        Assert.False((await ValidateAsync(otherKey)).IsValid);
        Assert.False((await ValidateAsync(otherAudience)).IsValid);
        Assert.False((await ValidateAsync(expiring, now: _time.GetUtcNow().AddMinutes(2))).IsValid);
    }

    [Fact]
    public async Task ATokenOfAnotherType_IsRefused()
    {
        var descriptor = new SecurityTokenDescriptor
        {
            TokenType = "at+jwt",
            Issuer = ISSUER,
            Audience = SERVER_URL,
            Expires = _time.GetUtcNow().UtcDateTime.AddMinutes(10),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(MCP_KEY)), SecurityAlgorithms.HmacSha256),
        };

        Assert.False((await ValidateAsync(new JsonWebTokenHandler().CreateToken(descriptor))).IsValid);
    }

    [Fact]
    public void AnMcpKeyThatIsTheSessionKey_FailsStartup()
    {
        var validator = new McpTokenKeyValidator(Options.Create(new JwtSettings { SecretKey = SESSION_KEY }));

        Assert.True(validator.Validate(null, Runtime(SESSION_KEY, SERVER_URL)).Failed);
        Assert.True(validator.Validate(null, Runtime(MCP_KEY, SERVER_URL)).Succeeded);
    }

    private PlatformMcpTokens Tokens(string key = MCP_KEY, string serverUrl = SERVER_URL)
    {
        return new PlatformMcpTokens(Options.Create(Runtime(key, serverUrl)), Options.Create(new JwtSettings { Issuer = ISSUER }), _time);
    }

    private Task<TokenValidationResult> ValidateAsync(string token, DateTimeOffset? now = null)
    {
        TokenValidationParameters parameters = PlatformMcpTokens.ValidationParameters(Runtime(MCP_KEY, SERVER_URL), ISSUER);
        DateTimeOffset at = now ?? _time.GetUtcNow();
        parameters.LifetimeValidator = (notBefore, expires, _, _) => notBefore <= at.UtcDateTime && at.UtcDateTime < expires;
        return new JsonWebTokenHandler().ValidateTokenAsync(token, parameters);
    }

    private static AgentRuntimeSettings Runtime(string key, string serverUrl)
    {
        return new AgentRuntimeSettings { McpServerUrl = serverUrl, McpTokenSigningKey = key };
    }
}
