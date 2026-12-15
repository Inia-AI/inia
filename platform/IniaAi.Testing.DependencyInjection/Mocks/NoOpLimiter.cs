using IniaAi.AiConnection.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.Testing.DependencyInjection.Mocks;

public class NoOpLimiter : TokenSlidingWindowRateLimiter
{
    public NoOpLimiter() : base(
        int.MaxValue,
        TimeSpan.Zero,
        new NullLogger<TokenSlidingWindowRateLimiter>())
    { }
}
