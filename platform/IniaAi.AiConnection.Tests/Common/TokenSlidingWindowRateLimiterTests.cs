using IniaAi.AiConnection.Common;
using IniaAi.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.AiConnection.Tests.Common;

/// <summary>
/// The window never holds more than its limit of input tokens a minute: a call granted but not yet
/// sent stays counted through a server report and through a long wait for a call slot, and a
/// waiting call gives up on time or when the limiter goes away.
/// </summary>
public sealed class TokenSlidingWindowRateLimiterTests : IDisposable
{
    private const int WINDOW_TOKENS = 100;

    private static readonly TimeSpan _window = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _signalCap = TimeSpan.FromSeconds(5);
    private static readonly DateTimeOffset _start = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    private readonly ManualClock _clock = new(_start);
    private readonly TokenSlidingWindowRateLimiter _limiter;

    public TokenSlidingWindowRateLimiterTests()
    {
        _limiter = new TokenSlidingWindowRateLimiter(
            WINDOW_TOKENS,
            _window,
            NullLogger<TokenSlidingWindowRateLimiter>.Instance,
            _clock);
    }

    public void Dispose()
    {
        _limiter.Dispose();
    }

    [Fact]
    public async Task ACallNotYetSent_StaysCounted_WhenTheServerReportsItsUsage()
    {
        TokenReservation sent = await _limiter.WaitForPermissionAsync(10, TestContext.Current.CancellationToken);
        _limiter.RecordSent(sent);
        TokenReservation notYetSent = await _limiter.WaitForPermissionAsync(60, TestContext.Current.CancellationToken);

        _limiter.UpdateServerLimits(remainingTokens: WINDOW_TOKENS - 10, ResetIn(TimeSpan.FromSeconds(30)), WINDOW_TOKENS);
        Task<TokenReservation> next = _limiter.WaitForPermissionAsync(60, TestContext.Current.CancellationToken);

        Assert.False(next.IsCompleted);

        _limiter.RecordSent(notYetSent);
        _clock.Advance(_window);
        _ = await next.WaitAsync(_signalCap, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ACallWaitingForASlotLongerThanTheWindow_StaysCounted()
    {
        TokenReservation waitingForASlot = await _limiter.WaitForPermissionAsync(90, TestContext.Current.CancellationToken);

        _clock.Advance(_window + TimeSpan.FromSeconds(1));
        Task<TokenReservation> next = _limiter.WaitForPermissionAsync(90, TestContext.Current.CancellationToken);

        Assert.False(next.IsCompleted);

        _limiter.RecordSent(waitingForASlot);
        DateTimeOffset sentAt = _clock.Now;
        _clock.Advance(_window);
        TokenReservation granted = await next.WaitAsync(_signalCap, TestContext.Current.CancellationToken);

        Assert.True(granted.CountedFrom >= (sentAt + _window).UtcDateTime);
    }

    [Fact]
    public async Task AWaitingCall_GivesUpAfterFiveMinutes()
    {
        _ = await _limiter.WaitForPermissionAsync(WINDOW_TOKENS, TestContext.Current.CancellationToken);
        Task<TokenReservation> waiting = _limiter.WaitForPermissionAsync(10, TestContext.Current.CancellationToken);

        _clock.Advance(TimeSpan.FromMinutes(5));

        TimeoutException timeout = await Assert.ThrowsAsync<TimeoutException>(() => waiting.WaitAsync(_signalCap, TestContext.Current.CancellationToken));
        Assert.Equal("WaitForPermissionAsync timed out after 5 minutes waiting for available tokens.", timeout.Message);
    }

    [Fact]
    public async Task DisposingTheLimiter_FailsTheCallsThatWait()
    {
        _ = await _limiter.WaitForPermissionAsync(WINDOW_TOKENS, TestContext.Current.CancellationToken);
        Task<TokenReservation> waiting = _limiter.WaitForPermissionAsync(10, TestContext.Current.CancellationToken);

        _limiter.Dispose();

        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting.WaitAsync(_signalCap, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EveryWaitingCall_FailsWithItsOwnError_WhenTheServerReportsNoBudgetForMoreThanTwoMinutes()
    {
        TokenReservation sent = await _limiter.WaitForPermissionAsync(WINDOW_TOKENS, TestContext.Current.CancellationToken);
        _limiter.RecordSent(sent);
        Task<TokenReservation> first = _limiter.WaitForPermissionAsync(10, TestContext.Current.CancellationToken);
        Task<TokenReservation> second = _limiter.WaitForPermissionAsync(10, TestContext.Current.CancellationToken);

        _limiter.UpdateServerLimits(remainingTokens: 0, ResetIn(TimeSpan.FromMinutes(3)), WINDOW_TOKENS);

        TokenBudgetExhaustedException firstError = await Assert.ThrowsAsync<TokenBudgetExhaustedException>(() => first.WaitAsync(_signalCap, TestContext.Current.CancellationToken));
        TokenBudgetExhaustedException secondError = await Assert.ThrowsAsync<TokenBudgetExhaustedException>(() => second.WaitAsync(_signalCap, TestContext.Current.CancellationToken));
        Assert.NotSame(firstError, secondError);
    }

    private DateTime ResetIn(TimeSpan after)
    {
        return (_clock.Now + after).UtcDateTime;
    }
}
