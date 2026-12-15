using IniaAi.AiConnection.Abstractions;
using IniaAi.AiConnection.Common;
using IniaAi.AiConnection.Common.ChatConnector;
using IniaAi.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.AiConnection.Tests.Common;

/// <summary>
/// A model call holds one of the connector's call slots only while it sends and receives. While it
/// waits for room in the input token window it holds none, so a small call that fits goes ahead of a
/// large call that waits, and the large call still starts as soon as the window has room for it.
/// </summary>
public sealed class ModelCallAdmissionTests
{
    private const int WINDOW_TOKENS = 100;

    private static readonly TimeSpan _window = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _signalCap = TimeSpan.FromSeconds(5);
    private static readonly DateTimeOffset _start = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    private readonly ManualClock _clock = new(_start);
    private readonly TokenSlidingWindowRateLimiter _limiter;

    public ModelCallAdmissionTests()
    {
        _limiter = new TokenSlidingWindowRateLimiter(
            WINDOW_TOKENS,
            _window,
            NullLogger<TokenSlidingWindowRateLimiter>.Instance,
            _clock);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ALargeCallWaitingForTokens_HoldsNoSlot_SoTwoSmallCallsRunBesideIt()
    {
        GuardedConnector connector = Connector(maxParallelCalls: 2);
        await connector.AnsweredCallAsync(80);

        HeldCall large = connector.Call(50);
        HeldCall first = connector.Call(5);
        HeldCall second = connector.Call(5);

        await Task.WhenAll(first.Started, second.Started).WaitAsync(_signalCap, Ct);
        Assert.False(large.Started.IsCompleted);

        first.Answer();
        second.Answer();
        _ = await Task.WhenAll(first.Result, second.Result).WaitAsync(_signalCap, Ct);
        Assert.False(large.Started.IsCompleted);

        _clock.Advance(_window);
        large.Answer();
        _ = await large.Result.WaitAsync(_signalCap, Ct);
    }

    [Fact]
    public async Task NoMoreCallsThanTheCap_AreEverInFlight()
    {
        GuardedConnector connector = Connector(maxParallelCalls: 2);
        List<HeldCall> calls = [.. Enumerable.Range(0, 5).Select(_ => connector.Call(10))];

        await Task.WhenAll(calls[0].Started, calls[1].Started).WaitAsync(_signalCap, Ct);
        Assert.Equal(2, calls.Count(call => call.Started.IsCompleted));

        foreach (HeldCall call in calls)
        {
            await call.Started.WaitAsync(_signalCap, Ct);
            call.Answer();
            _ = await call.Result.WaitAsync(_signalCap, Ct);
        }

        Assert.Equal(2, connector.MostInFlight);
    }

    [Fact]
    public async Task CallsThatTogetherExceedTheWindow_DoNotAllStartWithinOneMinute()
    {
        GuardedConnector connector = Connector(maxParallelCalls: 5);
        HeldCall[] calls = [connector.Call(40), connector.Call(40), connector.Call(40)];
        foreach (HeldCall call in calls)
        {
            call.Answer();
        }

        _ = await Task.WhenAll(calls[0].Result, calls[1].Result).WaitAsync(_signalCap, Ct);
        Assert.False(calls[2].Started.IsCompleted);

        _clock.Advance(_window);
        _ = await calls[2].Result.WaitAsync(_signalCap, Ct);

        Assert.True(calls[2].StartedAt - calls[0].StartedAt >= _window);
    }

    [Fact]
    public async Task AWaitingLargeCall_StartsOnceTheWindowHasRoom_WhileSmallCallsKeepArriving()
    {
        GuardedConnector connector = Connector(maxParallelCalls: 10);
        for (int call = 0; call < 5; call++)
        {
            await connector.AnsweredCallAsync(20);
            _clock.Advance(TimeSpan.FromSeconds(10));
        }

        HeldCall large = connector.Call(50);
        large.Answer();

        _clock.Advance(TimeSpan.FromSeconds(11));
        HeldCall firstSmall = connector.Call(20);
        firstSmall.Answer();

        _clock.Advance(TimeSpan.FromSeconds(10));
        HeldCall secondSmall = connector.Call(20);
        secondSmall.Answer();

        _clock.Advance(TimeSpan.FromSeconds(9));
        _ = await large.Result.WaitAsync(_signalCap, Ct);
        Assert.Equal(_start + TimeSpan.FromSeconds(80), large.StartedAt);

        _clock.Advance(TimeSpan.FromSeconds(10));
        _ = await firstSmall.Result.WaitAsync(_signalCap, Ct);
        _clock.Advance(TimeSpan.FromSeconds(10));
        _ = await secondSmall.Result.WaitAsync(_signalCap, Ct);

        Assert.True(firstSmall.StartedAt > large.StartedAt);
        Assert.True(secondSmall.StartedAt > large.StartedAt);
    }

    [Fact]
    public async Task AWaitingLargeCall_StartsOnTime_WhenTheServerReportsItsUsageAfterEveryCall()
    {
        GuardedConnector connector = Connector(maxParallelCalls: 10, reportsUsage: true);
        HeldCall early = connector.CallAnsweredAtOnce(50);
        Assert.True(early.Result.IsCompletedSuccessfully);

        HeldCall large = connector.Call(60);
        large.Answer();

        for (int call = 0; call < 9; call++)
        {
            _clock.Advance(TimeSpan.FromSeconds(6));
            _ = connector.CallAnsweredAtOnce(5);
        }

        _clock.Advance(TimeSpan.FromSeconds(6));
        _ = await large.Result.WaitAsync(_signalCap, Ct);

        Assert.Equal(_start + _window, large.StartedAt);
    }

    [Fact]
    public async Task ACallLargerThanTheWholeWindow_StillGoesOnceTheWindowIsEmpty()
    {
        GuardedConnector connector = Connector(maxParallelCalls: 2);
        await connector.AnsweredCallAsync(10);

        HeldCall giant = connector.Call(WINDOW_TOKENS * 3);
        giant.Answer();
        Assert.False(giant.Started.IsCompleted);

        _clock.Advance(_window);
        _ = await giant.Result.WaitAsync(_signalCap, Ct);
    }

    [Fact]
    public async Task ACallWaitsWhileTheServerReportsNoBudget_AndGoesWhenItReportsRoom()
    {
        GuardedConnector connector = Connector(maxParallelCalls: 2);
        DateTime resetUtc = (_start + TimeSpan.FromSeconds(30)).UtcDateTime;
        _limiter.UpdateServerLimits(remainingTokens: 0, resetUtc, WINDOW_TOKENS);

        HeldCall call = connector.Call(10);
        call.Answer();
        Assert.False(call.Started.IsCompleted);

        _limiter.UpdateServerLimits(remainingTokens: 60, resetUtc, WINDOW_TOKENS);
        _ = await call.Result.WaitAsync(_signalCap, Ct);
    }

    [Fact]
    public async Task ACallFails_WhenTheServerReportsNoBudgetForMoreThanTwoMinutes()
    {
        GuardedConnector connector = Connector(maxParallelCalls: 2);
        DateTime resetUtc = (_start + TimeSpan.FromMinutes(3)).UtcDateTime;
        _limiter.UpdateServerLimits(remainingTokens: 0, resetUtc, WINDOW_TOKENS);

        HeldCall call = connector.Call(10);

        _ = await Assert.ThrowsAsync<TokenBudgetExhaustedException>(() => call.Result.WaitAsync(_signalCap, Ct));
    }

    [Fact]
    public async Task ACancelledWaitingCall_LetsTheCallBehindItGo()
    {
        GuardedConnector connector = Connector(maxParallelCalls: 5);
        for (int call = 0; call < 4; call++)
        {
            await connector.AnsweredCallAsync(20);
            _clock.Advance(TimeSpan.FromSeconds(10));
        }

        using var cancellation = new CancellationTokenSource();
        HeldCall large = connector.CancellableCall(50, cancellation.Token);
        HeldCall small = connector.Call(20);
        small.Answer();
        Assert.False(small.Started.IsCompleted);

        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => large.Result.WaitAsync(_signalCap, Ct));
        _ = await small.Result.WaitAsync(_signalCap, Ct);
    }

    [Fact]
    public async Task ACallCancelledWhileWaitingForASlot_GivesBackItsTokens()
    {
        GuardedConnector connector = Connector(maxParallelCalls: 1);
        HeldCall inFlight = connector.Call(10);
        await inFlight.Started.WaitAsync(_signalCap, Ct);

        using var cancellation = new CancellationTokenSource();
        HeldCall cancelled = connector.CancellableCall(90, cancellation.Token);
        await cancellation.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.Result.WaitAsync(_signalCap, Ct));

        HeldCall next = connector.Call(90);
        next.Answer();
        inFlight.Answer();

        _ = await next.Result.WaitAsync(_signalCap, Ct);
    }

    private GuardedConnector Connector(int maxParallelCalls, bool reportsUsage = false)
    {
        return new GuardedConnector(maxParallelCalls, _limiter, _clock, reportsUsage);
    }

    /// <summary>
    /// Sends through the connector base. With <c>reportsUsage</c> it plays the Anthropic API too: after
    /// each answer it reports the input tokens it received in the last window, as the rate limit
    /// headers do.
    /// </summary>
    private sealed class GuardedConnector(int maxParallelCalls, TokenSlidingWindowRateLimiter limiter, ManualClock clock, bool reportsUsage)
        : BaseChatConnector(NullLogger.Instance, maxParallelCalls, limiter)
    {
        private readonly Lock _countLock = new();
        private readonly List<(DateTimeOffset At, int Tokens)> _received = [];
        private int _inFlight;

        public int MostInFlight { get; private set; }

        public HeldCall Call(int estimatedTokens)
        {
            return CancellableCall(estimatedTokens, CancellationToken.None);
        }

        public HeldCall CancellableCall(int estimatedTokens, CancellationToken cancellationToken)
        {
            return Send(new HeldCall(), estimatedTokens, cancellationToken);
        }

        public HeldCall CallAnsweredAtOnce(int estimatedTokens)
        {
            var call = new HeldCall();
            call.Answer();
            return Send(call, estimatedTokens, CancellationToken.None);
        }

        private HeldCall Send(HeldCall call, int estimatedTokens, CancellationToken cancellationToken)
        {
            call.Result = SendRequestWithGuardsAsync(estimatedTokens, () => SendAsync(call, estimatedTokens), cancellationToken);
            return call;
        }

        public async Task AnsweredCallAsync(int estimatedTokens)
        {
            HeldCall call = Call(estimatedTokens);
            call.Answer();
            _ = await call.Result.WaitAsync(_signalCap, Ct);
        }

        private async Task<ResponseContentSequence> SendAsync(HeldCall call, int estimatedTokens)
        {
            lock (_countLock)
            {
                _inFlight++;
                MostInFlight = Math.Max(MostInFlight, _inFlight);
                _received.Add((clock.Now, estimatedTokens));
            }

            call.MarkStarted(clock.Now);

            try
            {
                ResponseContentSequence reply = await call.Reply;
                if (reportsUsage)
                {
                    TokenRateLimiter.UpdateServerLimits(WINDOW_TOKENS - ReceivedInTheLastWindow(), (clock.Now + _window).UtcDateTime, WINDOW_TOKENS);
                }

                return reply;
            }
            finally
            {
                lock (_countLock)
                {
                    _inFlight--;
                }
            }
        }

        private int ReceivedInTheLastWindow()
        {
            lock (_countLock)
            {
                return _received.Where(received => received.At > clock.Now - _window).Sum(received => received.Tokens);
            }
        }
    }

    private sealed class HeldCall
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<ResponseContentSequence> _reply = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public DateTimeOffset StartedAt { get; private set; }

        public Task<ResponseContentSequence> Result { get; set; } = Task.FromResult(new ResponseContentSequence());

        public Task<ResponseContentSequence> Reply => _reply.Task;

        public void MarkStarted(DateTimeOffset at)
        {
            StartedAt = at;
            _started.SetResult();
        }

        public void Answer()
        {
            _reply.SetResult(new ResponseContentSequence());
        }
    }
}
