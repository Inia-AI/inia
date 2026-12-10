namespace IniaAi.Testing;

/// <summary>
/// A clock that moves only when a test moves it, and fires each timer made on it as it passes the
/// timer's due time, so code that acts on a timer runs without waiting. Unlike
/// <see cref="SettableClock"/>, whose timers run on real time.
/// </summary>
public sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    private readonly Lock _timersLock = new();
    private readonly List<ManualTimer> _timers = [];

    public DateTimeOffset Now { get; private set; } = now;

    public override DateTimeOffset GetUtcNow()
    {
        return Now;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ManualTimer timer = new(this, callback, state);
        _ = timer.Change(dueTime, period);

        lock (_timersLock)
        {
            _timers.Add(timer);
        }

        return timer;
    }

    public void Advance(TimeSpan by)
    {
        DateTimeOffset target = Now + by;

        while (NextDueBy(target) is { } timer)
        {
            Now = timer.DueAt!.Value;
            timer.Fire();
        }

        Now = target;
    }

    private ManualTimer? NextDueBy(DateTimeOffset target)
    {
        lock (_timersLock)
        {
            return _timers
                .Where(timer => timer.DueAt <= target)
                .MinBy(timer => timer.DueAt);
        }
    }

    private void Forget(ManualTimer timer)
    {
        lock (_timersLock)
        {
            _ = _timers.Remove(timer);
        }
    }

    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period;

        public DateTimeOffset? DueAt { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : clock.Now + dueTime;
            _period = period;
            return true;
        }

        public void Fire()
        {
            DueAt = _period == Timeout.InfiniteTimeSpan || _period == TimeSpan.Zero ? null : DueAt + _period;
            callback(state);
        }

        public void Dispose()
        {
            DueAt = null;
            clock.Forget(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
