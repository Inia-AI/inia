using Microsoft.Extensions.Logging;

namespace IniaAi.AiConnection.Common;

/// <summary>
/// A thread-safe sliding window limit on the input tokens that model calls send, corrected by the
/// budget the server reports in Anthropic's rate limit headers.
/// </summary>
/// <remarks>
/// Calls that do not fit wait in arrival order. A later call that fits goes ahead of the first waiting
/// call only when it leaves the first one's start time unchanged, so a small call does not queue behind
/// a large one that waits for room, and a stream of small calls never starves the large one.
/// </remarks>
public class TokenSlidingWindowRateLimiter : IDisposable, IAsyncDisposable
{
    private static readonly TimeSpan _maxWait = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _maxServerResetWait = TimeSpan.FromSeconds(120);

    private readonly TimeSpan _window;
    private readonly ILogger<TokenSlidingWindowRateLimiter> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ITimer _wakeTimer;
    private readonly Lock _lock = new();
    private readonly LinkedList<TokenReservation> _sent = new();
    private readonly LinkedList<Waiter> _waiters = new();

    private int _tokenLimit;
    private long _sentTokens;
    private long _unsentTokens;
    private DateTime? _lastServerResetUtc;
    private int? _lastServerRemainingTokens;

    private bool _disposed;

    /// <summary>
    /// Creates a new sliding window limiter.
    /// </summary>
    /// <param name="tokenLimit">Initial max tokens per window.</param>
    /// <param name="window">Sliding window duration.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="timeProvider">The clock; the system clock when omitted.</param>
    public TokenSlidingWindowRateLimiter(
        int tokenLimit,
        TimeSpan window,
        ILogger<TokenSlidingWindowRateLimiter> logger,
        TimeProvider? timeProvider = null)
    {
        _tokenLimit = tokenLimit;
        _window = window;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;

        // The limiter outlives the call that builds it, so its timer must not carry that call's ambient state.
        using (ExecutionContext.SuppressFlow())
        {
            _wakeTimer = _timeProvider.CreateTimer(_ => OnWake(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Waits until the window has room for the estimated tokens and reserves them. Pass the reservation
    /// to <see cref="RecordSent"/> when the call is sent, or to <see cref="ReleaseUnsent"/> if it never is;
    /// until then it stays counted. Throws <see cref="TokenBudgetExhaustedException"/> when the server
    /// reports its budget spent for more than two minutes, and <see cref="TimeoutException"/> after five
    /// minutes of waiting.
    /// </summary>
    /// <param name="estimatedTokens">Estimated input tokens for this call. An estimate above the window's limit counts as the limit.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task<TokenReservation> WaitForPermissionAsync(int estimatedTokens, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        Waiter waiter;

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (estimatedTokens > _tokenLimit)
            {
                _logger.LogWarning(
                    "WaitForPermissionAsync: estimate {Estimated} exceeds window limit {Limit}.",
                    estimatedTokens, _tokenLimit);
            }

            DateTime now = UtcNow;
            RemoveExpiredReservations(now);

            if (SecondsUntilServerReset(now) is { } resetWaitSeconds)
            {
                LogServerBudgetExhausted(resetWaitSeconds);
                if (resetWaitSeconds > _maxServerResetWait.TotalSeconds)
                {
                    throw ServerBudgetExhausted(resetWaitSeconds);
                }
            }

            int tokens = Capped(estimatedTokens);
            bool fits = Fits(tokens)
                && (_waiters.First is not { } first || tokens <= RoomBesideFirstWaiter(first.Value));

            if (fits)
            {
                return Reserve(tokens, now);
            }

            waiter = new Waiter(estimatedTokens, now + _maxWait);
            _waiters.AddLast(waiter.Node);

            _logger.LogDebug(
                "TokenLimiter local throttling: used={Used} est={Est} remaining={Remaining}/{Limit} — waiting, {Waiting} in line",
                UsedTokens, tokens, _tokenLimit - UsedTokens, _tokenLimit, _waiters.Count);

            ScheduleWake(now);
        }

        await using CancellationTokenRegistration registration = ct.Register(() => Abandon(waiter, ct));
        return await waiter.Granted.Task;
    }

    /// <summary>
    /// Counts a reservation from now, the moment its call is sent, for a full window. A call that waited
    /// for a call slot after its reservation stayed counted all along, so the window never holds more
    /// than its limit.
    /// </summary>
    public void RecordSent(TokenReservation reservation)
    {
        lock (_lock)
        {
            if (!reservation.IsPending)
            {
                return;
            }

            reservation.IsPending = false;
            _unsentTokens -= reservation.Tokens;

            DateTime now = UtcNow;
            reservation.CountedFrom = now;
            _sent.AddLast(reservation.Node);
            _sentTokens += reservation.Tokens;

            // The waiting calls had no sent call to wake on until this one.
            if (_sent.First == reservation.Node)
            {
                ScheduleWake(now);
            }
        }
    }

    /// <summary>
    /// Gives back the tokens of a call that was never sent, so the calls that wait can use them.
    /// </summary>
    public void ReleaseUnsent(TokenReservation reservation)
    {
        lock (_lock)
        {
            if (!reservation.IsPending)
            {
                return;
            }

            reservation.IsPending = false;
            _unsentTokens -= reservation.Tokens;

            if (!_disposed)
            {
                GrantWaiters(UtcNow);
            }
        }
    }

    /// <summary>
    /// Updates the server limits and synchronizes usage.
    /// </summary>
    public void UpdateServerLimits(int remainingTokens, DateTime resetUtc, int? newTokenLimit = null)
    {
        lock (_lock)
        {
            _lastServerRemainingTokens = remainingTokens;
            _lastServerResetUtc = resetUtc;

            if (newTokenLimit.HasValue && newTokenLimit.Value != _tokenLimit)
            {
                _logger.LogDebug(
                    "Server limit changed: old={Old} -> new={New}.",
                    _tokenLimit, newTokenLimit.Value);
                _tokenLimit = newTokenLimit.Value;
            }

            int serverUsed = _tokenLimit - remainingTokens;
            DateTime now = UtcNow;
            RemoveExpiredReservations(now);
            SyncServerUsage(serverUsed, now);

            _logger.LogDebug(
                "Server limit updated: remaining={Remaining}, reset={ResetUtc}, synced used={Used}",
                remainingTokens, resetUtc, serverUsed);

            if (!_disposed)
            {
                GrantWaiters(now);
            }
        }
    }

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    private long UsedTokens => _sentTokens + _unsentTokens;

    private int Capped(int estimatedTokens)
    {
        return Math.Min(estimatedTokens, _tokenLimit);
    }

    private bool Fits(int tokens)
    {
        return UsedTokens + tokens <= _tokenLimit;
    }

    /// <summary>
    /// The tokens later calls may take without delaying the first waiting call: the room left at the
    /// moment enough sent calls leave the window to let that call in. A reservation made now lasts past
    /// that moment, and a call not yet sent is still counted then, so both count against this room.
    /// </summary>
    private long RoomBesideFirstWaiter(Waiter first)
    {
        int firstTokens = Capped(first.Tokens);
        long usedWhenFirstFits = UsedTokens;

        for (LinkedListNode<TokenReservation>? node = _sent.First;
             node is not null && usedWhenFirstFits + firstTokens > _tokenLimit;
             node = node.Next)
        {
            usedWhenFirstFits -= node.Value.Tokens;
        }

        return _tokenLimit - firstTokens - usedWhenFirstFits;
    }

    private TokenReservation Reserve(int tokens, DateTime now)
    {
        _logger.LogDebug(
            "TokenLimiter granted: used={Used} est={Est} remaining={Remaining}/{Limit}",
            UsedTokens, tokens, _tokenLimit - UsedTokens, _tokenLimit);

        _unsentTokens += tokens;
        return new TokenReservation(tokens, now, isPending: true);
    }

    private void Remove(TokenReservation sent)
    {
        if (sent.Node.List is null)
        {
            return;
        }

        _sent.Remove(sent.Node);
        _sentTokens -= sent.Tokens;
    }

    private void GrantWaiters(DateTime now)
    {
        RemoveExpiredReservations(now);
        FailWaitersThatCannotGo(now);

        while (_waiters.First is { } first && Fits(Capped(first.Value.Tokens)))
        {
            _waiters.RemoveFirst();
            _ = first.Value.Granted.TrySetResult(Reserve(Capped(first.Value.Tokens), now));
        }

        if (_waiters.First is { } blocked)
        {
            long room = RoomBesideFirstWaiter(blocked.Value);
            LinkedListNode<Waiter>? later = blocked.Next;

            while (later is not null && room > 0)
            {
                LinkedListNode<Waiter>? next = later.Next;
                int tokens = Capped(later.Value.Tokens);
                if (tokens <= room && Fits(tokens))
                {
                    _waiters.Remove(later);
                    _ = later.Value.Granted.TrySetResult(Reserve(tokens, now));
                    room -= tokens;
                }

                later = next;
            }
        }

        ScheduleWake(now);
    }

    private void FailWaitersThatCannotGo(DateTime now)
    {
        double? exhaustedForSeconds = SecondsUntilServerReset(now) is { } resetWaitSeconds
            && resetWaitSeconds > _maxServerResetWait.TotalSeconds
                ? resetWaitSeconds
                : null;

        if (exhaustedForSeconds is { } loggedWait && _waiters.Count > 0)
        {
            LogServerBudgetExhausted(loggedWait);
        }

        LinkedListNode<Waiter>? node = _waiters.First;
        while (node is not null)
        {
            LinkedListNode<Waiter>? next = node.Next;
            Exception? failure = exhaustedForSeconds is { } wait
                ? ServerBudgetExhausted(wait)
                : node.Value.GiveUpAt <= now
                    ? new TimeoutException("WaitForPermissionAsync timed out after 5 minutes waiting for available tokens.")
                    : null;

            if (failure is not null)
            {
                _waiters.Remove(node);
                _ = node.Value.Granted.TrySetException(failure);
            }

            node = next;
        }
    }

    /// <summary>
    /// The seconds until the server's budget resets, while the server reports none of it left.
    /// </summary>
    private double? SecondsUntilServerReset(DateTime now)
    {
        return _lastServerRemainingTokens == 0 && _lastServerResetUtc is { } resetUtc && now < resetUtc
            ? (resetUtc - now).TotalSeconds
            : null;
    }

    private void LogServerBudgetExhausted(double resetWaitSeconds)
    {
        _logger.LogWarning(
            "Server budget exhausted — must wait ~{WaitSeconds:F1}s until reset at {ResetUtc}.",
            resetWaitSeconds, _lastServerResetUtc);
    }

    private static TokenBudgetExhaustedException ServerBudgetExhausted(double resetWaitSeconds)
    {
        return new TokenBudgetExhaustedException($"Server token budget exhausted. Wait for {resetWaitSeconds} seconds.");
    }

    private void ScheduleWake(DateTime now)
    {
        if (_disposed)
        {
            return;
        }

        if (_waiters.First is not { } first)
        {
            _ = _wakeTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        DateTime wakeAt = first.Value.GiveUpAt;
        if (_sent.First is { } oldest && oldest.Value.CountedFrom + _window < wakeAt)
        {
            wakeAt = oldest.Value.CountedFrom + _window;
        }

        TimeSpan due = wakeAt > now ? wakeAt - now : TimeSpan.Zero;
        _ = _wakeTimer.Change(due, Timeout.InfiniteTimeSpan);
    }

    private void OnWake()
    {
        lock (_lock)
        {
            if (!_disposed)
            {
                GrantWaiters(UtcNow);
            }
        }
    }

    private void Abandon(Waiter waiter, CancellationToken ct)
    {
        lock (_lock)
        {
            if (waiter.Node.List is null)
            {
                return;
            }

            _waiters.Remove(waiter.Node);
            if (!_disposed)
            {
                GrantWaiters(UtcNow);
            }
        }

        _ = waiter.Granted.TrySetCanceled(ct);
    }

    /// <summary>
    /// Brings the sent calls in the window to the server's figure while each keeps its own send time,
    /// so the window still knows when room comes back. A higher server figure adds the difference as
    /// one call sent now; a lower one takes the difference off the oldest sent calls. Calls not yet
    /// sent stay counted: the server has not seen them.
    /// </summary>
    private void SyncServerUsage(int actualServerUsed, DateTime now)
    {
        if (actualServerUsed > _sentTokens)
        {
            var correction = new TokenReservation((int)(actualServerUsed - _sentTokens), now, isPending: false);
            _sent.AddLast(correction.Node);
            _sentTokens += correction.Tokens;
        }
        else
        {
            long excess = _sentTokens - actualServerUsed;
            while (excess > 0 && _sent.First is { } oldest)
            {
                if (oldest.Value.Tokens <= excess)
                {
                    excess -= oldest.Value.Tokens;
                    Remove(oldest.Value);
                }
                else
                {
                    oldest.Value.Tokens -= (int)excess;
                    _sentTokens -= excess;
                    excess = 0;
                }
            }
        }

        _logger.LogDebug(
            "Sliding window synced to real server usage: used = {Used}",
            actualServerUsed);
    }

    private void RemoveExpiredReservations(DateTime now)
    {
        int expired = 0;

        while (_sent.First is { } oldest && oldest.Value.CountedFrom + _window <= now)
        {
            Remove(oldest.Value);
            expired++;
        }

        if (expired > 0)
        {
            _logger.LogDebug("Removed {Expired} expired token chunks.", expired);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        List<Waiter> abandoned;

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _wakeTimer.Dispose();
            abandoned = [.. _waiters];
            _waiters.Clear();
        }

        foreach (Waiter waiter in abandoned)
        {
            _ = waiter.Granted.TrySetException(new ObjectDisposedException(nameof(TokenSlidingWindowRateLimiter)));
        }

        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed class Waiter
    {
        public Waiter(int tokens, DateTime giveUpAt)
        {
            Tokens = tokens;
            GiveUpAt = giveUpAt;
            Node = new LinkedListNode<Waiter>(this);
        }

        public int Tokens { get; }

        public DateTime GiveUpAt { get; }

        public LinkedListNode<Waiter> Node { get; }

        public TaskCompletionSource<TokenReservation> Granted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

/// <summary>
/// The input tokens one model call holds in a <see cref="TokenSlidingWindowRateLimiter"/>'s window.
/// </summary>
public sealed class TokenReservation
{
    internal TokenReservation(int tokens, DateTime countedFrom, bool isPending)
    {
        Tokens = tokens;
        CountedFrom = countedFrom;
        IsPending = isPending;
        Node = new LinkedListNode<TokenReservation>(this);
    }

    /// <summary>
    /// The tokens the window counts for the call.
    /// </summary>
    public int Tokens { get; internal set; }

    /// <summary>
    /// When the call was granted, and once it is sent, when it was sent. A sent call stops counting a
    /// window after it was sent; a call not yet sent counts until it is sent or released.
    /// </summary>
    public DateTime CountedFrom { get; internal set; }

    internal bool IsPending { get; set; }

    internal LinkedListNode<TokenReservation> Node { get; }
}

/// <summary>
/// Thrown when the server reports token budget exhausted and local limiter must back off.
/// </summary>
public class TokenBudgetExhaustedException : Exception
{
    public TokenBudgetExhaustedException(string message) : base(message) { }
}
