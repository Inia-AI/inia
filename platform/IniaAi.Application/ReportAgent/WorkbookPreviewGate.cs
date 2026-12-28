using IniaAi.Configuration.Platform;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Limits how many workbook previews this host works out at once
/// (<see cref="ReportAgentSettings.MaxWorkbookPreviewsAtOnce"/>), since each holds two whole files in memory. One gate
/// serves every request. A caller over the limit waits for a place for <see cref="Patience"/> and then gets none.
/// </summary>
public sealed class WorkbookPreviewGate
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _places;
    private readonly TimeProvider _clock;

    public WorkbookPreviewGate(IOptions<ReportAgentSettings> settings, TimeProvider clock)
    {
        _places = new SemaphoreSlim(settings.Value.MaxWorkbookPreviewsAtOnce);
        _clock = clock;
    }

    /// <summary>A place, which the caller gives back by disposing it; null when none came free in time.</summary>
    public async Task<IDisposable?> EnterAsync(CancellationToken cancellationToken)
    {
        using var patience = new CancellationTokenSource(Patience, _clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, patience.Token);
        try
        {
            await _places.WaitAsync(either.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        return new Place(_places);
    }

    private sealed class Place(SemaphoreSlim places) : IDisposable
    {
        private SemaphoreSlim? _held = places;

        public void Dispose()
        {
            _ = Interlocked.Exchange(ref _held, null)?.Release();
        }
    }
}
