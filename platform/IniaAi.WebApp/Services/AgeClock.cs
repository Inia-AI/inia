namespace IniaAi.WebApp.Services;

/// <summary>
/// The moment every age on a user's screens is measured from. It moves on in steps instead of
/// reading the time at each render, so two ages of one moment always agree, however far apart they
/// render; each step tells the ages on screen to read again, so an age that stays on screen stays current.
/// </summary>
public sealed class AgeClock : IDisposable
{
    private static readonly TimeSpan _step = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _time;
    private readonly ITimer _timer;

    public AgeClock(TimeProvider time)
    {
        _time = time;
        NowUtc = time.GetUtcNow().UtcDateTime;
        _timer = time.CreateTimer(_ => MoveOn(), null, _step, _step);
    }

    public DateTime NowUtc { get; private set; }

    public event Action? MovedOn;

    private void MoveOn()
    {
        NowUtc = _time.GetUtcNow().UtcDateTime;
        MovedOn?.Invoke();
    }

    public void Dispose()
    {
        _timer.Dispose();
    }
}
