using IniaAi.Application.ReportAgent;
using IniaAi.Configuration.Platform;
using IniaAi.Testing;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>The limit on workbook previews at once: a caller over it waits its turn, and is not left waiting for ever.</summary>
public class WorkbookPreviewGateTests
{
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task ACallerOverTheLimit_GetsThePlaceAnotherGivesBack()
    {
        WorkbookPreviewGate gate = Gate(places: 2);
        IDisposable first = Assert.IsAssignableFrom<IDisposable>(await gate.EnterAsync(_ct));
        _ = Assert.IsAssignableFrom<IDisposable>(await gate.EnterAsync(_ct));

        Task<IDisposable?> third = gate.EnterAsync(_ct);
        Assert.False(third.IsCompleted);
        first.Dispose();

        Assert.NotNull(await third);
    }

    [Fact]
    public async Task ACallerWhoWaitedTooLong_GetsNone_AndTakesNoPlaceLater()
    {
        WorkbookPreviewGate gate = Gate(places: 1);
        IDisposable first = Assert.IsAssignableFrom<IDisposable>(await gate.EnterAsync(_ct));
        Task<IDisposable?> second = gate.EnterAsync(_ct);

        _clock.Advance(WorkbookPreviewGate.Patience);

        Assert.Null(await second);
        first.Dispose();
        first.Dispose();
        Assert.NotNull(await gate.EnterAsync(_ct));
        Assert.False(gate.EnterAsync(_ct).IsCompleted);
    }

    [Fact]
    public async Task ACallerWhoLeaves_IsNotToldToTryAgain()
    {
        WorkbookPreviewGate gate = Gate(places: 1);
        using IDisposable? first = await gate.EnterAsync(_ct);
        using var left = new CancellationTokenSource();
        Task<IDisposable?> second = gate.EnterAsync(left.Token);

        await left.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
    }

    private WorkbookPreviewGate Gate(int places)
    {
        return new WorkbookPreviewGate(Options.Create(new ReportAgentSettings { MaxWorkbookPreviewsAtOnce = places }), _clock);
    }
}
