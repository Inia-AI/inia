using IniaAi.FileFormats.ContractTests;
using IniaAi.FileFormats.Pdf.Pdfium;

namespace IniaAi.FileFormats.Tests.Pdf;

[CollectionDefinition(nameof(BusyThreadPoolCollection), DisableParallelization = true)]
public sealed class BusyThreadPoolCollection;

/// <summary>
/// A worker's error output reaches its failure message while every thread of the pool is busy, as it is on a loaded
/// server or a CI runner. The test holds the pool's threads, so it runs alone.
/// </summary>
[Collection(nameof(BusyThreadPoolCollection))]
public sealed class PdfiumWorkerBusyThreadPoolTests
{
    private const string SHELL = "/bin/sh";
    private static readonly TimeSpan _answerTimeLimit = TimeSpan.FromSeconds(30);

    [Fact]
    public void Open_OnAWorkerThatStopsWhileThePoolIsBusy_StillCarriesWhatTheWorkerWroteToItsErrorOutput()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This case starts a POSIX shell as a stand-in worker.");
        var format = new PdfiumPdfFormat(new PdfiumWorkerLimit(1), _answerTimeLimit, new PdfiumWorkerCommand(SHELL, ["-c", "echo 'process: blocked' >&2; exit 1"]));
        var release = new ManualResetEvent(false);
        ThreadPool.GetMinThreads(out int poolThreads, out _);
        for (int index = 0; index < poolThreads * 4; index++)
        {
            _ = ThreadPool.UnsafeQueueUserWorkItem(static gate => gate.WaitOne(), release, preferLocal: false);
        }

        try
        {
            PdfiumWorkerException failure = Assert.Throws<PdfiumWorkerException>(
                () => format.Open(ContractFixture.Stream(ContractFixture.THREE_PAGES_PDF), "busy.pdf"));

            Assert.Contains("process: blocked", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            _ = release.Set();
        }
    }
}
