namespace IniaAi.Common.Interfaces.Services.AgentRuntime;

/// <summary>
/// The token a conversation turn carries to the platform's MCP server: typed
/// <see cref="TYPE"/>, its audience the server's address, signed with its own key, and holding the
/// user, the run, the conversation, the turn and the conversation's purpose, nothing else. It
/// lives until the turn's deadline plus <see cref="PAST_TURN_DEADLINE_MINUTES"/>, never longer
/// than <see cref="MAX_LIFETIME_MINUTES"/>. The token names a turn; every call checks that turn
/// in the database, so cancelling the turn ends the token at once.
/// </summary>
public static class PlatformMcpToken
{
    /// <summary>The JWT <c>typ</c> header. Never <c>at+jwt</c>, so no session route accepts it.</summary>
    public const string TYPE = "inia-report-mcp+jwt";

    public const string USER_CLAIM = "sub";
    public const string EXECUTION_CLAIM = "exec";
    public const string CONVERSATION_CLAIM = "conv";
    public const string TURN_CLAIM = "turn";
    public const string PURPOSE_CLAIM = "purpose";

    public const int PAST_TURN_DEADLINE_MINUTES = 5;
    public const int MAX_LIFETIME_MINUTES = 60;

    /// <summary>The claims of a token beside the registered ones (iss, aud, iat, nbf, exp, jti).</summary>
    public static IReadOnlyList<string> SubjectClaims { get; } =
        [USER_CLAIM, EXECUTION_CLAIM, CONVERSATION_CLAIM, TURN_CLAIM, PURPOSE_CLAIM];

    /// <summary>How long a turn's token lives: its deadline plus five minutes, at most an hour.</summary>
    public static TimeSpan LifetimeFor(TimeSpan? turnDeadline)
    {
        TimeSpan max = TimeSpan.FromMinutes(MAX_LIFETIME_MINUTES);
        if (turnDeadline is not TimeSpan deadline)
        {
            return max;
        }

        TimeSpan lifetime = deadline + TimeSpan.FromMinutes(PAST_TURN_DEADLINE_MINUTES);
        return lifetime < max ? lifetime : max;
    }
}

/// <summary>Who and what a token is for.</summary>
public sealed record PlatformMcpTokenSubject(
    string UserId,
    string ExecutionId,
    string ConversationId,
    string TurnId,
    string Purpose);

/// <summary>Mints the token a turn carries to the platform's MCP server (<see cref="PlatformMcpToken"/>).</summary>
public interface IPlatformMcpTokens
{
    /// <summary>The address the runtime reaches the server at, which is also the token's audience; null when no server is configured.</summary>
    string? ServerUrl { get; }

    /// <summary>A token for <paramref name="subject"/> that lives <paramref name="lifetime"/>.</summary>
    string Mint(PlatformMcpTokenSubject subject, TimeSpan lifetime);
}
