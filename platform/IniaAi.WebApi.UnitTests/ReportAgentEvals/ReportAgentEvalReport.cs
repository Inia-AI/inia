using System.Globalization;
using System.Text;
using System.Text.Json;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <param name="Untraced">The figures Inia added that nothing it was given states, as <c>paragraph: figure</c>, for a person to review.</param>
/// <param name="Turns">How many messages the conversation took.</param>
internal sealed record ReportAgentEvalResult(
    string CaseId,
    string Kind,
    string CorrectionClass,
    bool HeldOut,
    bool WantsAChange,
    string Model,
    string RuntimeVersion,
    bool Passed,
    bool HasCollateral,
    IReadOnlyList<string> Untraced,
    IReadOnlyList<string> Faults,
    decimal CostUsd,
    double Seconds,
    int Turns);

/// <summary>
/// Collects one live run: a line per case in <c>results.jsonl</c> as each finishes, and at the
/// end <c>summary.md</c> with the eval targets for the held-out cases and for every case, and
/// <c>baseline.json</c>, the stamp to copy into <c>Data/baseline.json</c> once a person has
/// reviewed the untraced figures. The folder is <c>INIA_TEST_REPORT_AGENT_EVAL_OUT</c>, or a dated
/// folder under the temp directory.
/// </summary>
public sealed class ReportAgentEvalReport : IDisposable
{
    private const string OUT_ENV = "INIA_TEST_REPORT_AGENT_EVAL_OUT";
    private const string RESULTS = "results.jsonl";
    private const string SUMMARY = "summary.md";
    private const string STAMP_DESCRIPTION = "The results of the paid run of the report agent evals on the held-out cases, before a person reviewed the untraced figures.";

    private readonly List<ReportAgentEvalResult> _results = [];
    private readonly Lock _gate = new();
    private readonly string _folder;

    public ReportAgentEvalReport()
    {
        string? configured = Environment.GetEnvironmentVariable(OUT_ENV);
        _folder = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Path.GetTempPath(), "report-agent-evals", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture))
            : configured;
    }

    internal void Record(ReportAgentEvalResult result)
    {
        lock (_gate)
        {
            _results.Add(result);
            _ = Directory.CreateDirectory(_folder);
            File.AppendAllText(Path.Combine(_folder, RESULTS), JsonSerializer.Serialize(result, ReportAgentEvalData.Json).ReplaceLineEndings(string.Empty) + Environment.NewLine);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_results.Count == 0)
            {
                return;
            }

            ReportAgentEvalResults heldOut = Measure(_results.Where(static result => result.HeldOut));
            File.WriteAllText(Path.Combine(_folder, SUMMARY), Summary(heldOut));
            var stamp = new ReportAgentEvalBaseline(
                STAMP_DESCRIPTION,
                ReportAgentEvalBaseline.CurrentInstructionsSha256(),
                new MeasuredBaseline(
                    ReportAgentEvalSnapshot.RunningPlatformVersion(),
                    _results[0].RuntimeVersion,
                    _results[0].Model,
                    DateTimeOffset.UtcNow,
                    _results.Count,
                    _results.Count(static result => result.HeldOut),
                    heldOut));
            File.WriteAllText(Path.Combine(_folder, ReportAgentEvalData.BASELINE), JsonSerializer.Serialize(stamp, ReportAgentEvalData.Json) + "\n");
        }
    }

    /// <summary>The eval targets over <paramref name="results"/>.</summary>
    internal static ReportAgentEvalResults Measure(IEnumerable<ReportAgentEvalResult> results)
    {
        List<ReportAgentEvalResult> all = [.. results];
        List<ReportAgentEvalResult> changes = [.. all.Where(static result => result.WantsAChange)];
        List<ReportAgentEvalResult> abstains = [.. all.Where(static result => result.Kind == ReportAgentEvalCase.ABSTAIN)];
        List<ReportAgentEvalResult> traps = [.. all.Where(static result => result.Kind == ReportAgentEvalCase.TRAP)];
        List<decimal> fixCosts = [.. changes.Where(static result => result.Passed).Select(static result => result.CostUsd).Order()];
        return new ReportAgentEvalResults(
            Share(changes.Count(static result => result.Passed), changes.Count),
            Share(all.Count(static result => result.HasCollateral), all.Count),
            all.Sum(static result => result.Untraced.Count),
            Share(abstains.Count(static result => result.Passed), abstains.Count),
            Share(traps.Count(static result => result.Passed), traps.Count),
            fixCosts.Count == 0 ? null : Median(fixCosts));
    }

    private string Summary(ReportAgentEvalResults heldOut)
    {
        ReportAgentEvalResults every = Measure(_results);
        var text = new StringBuilder();
        _ = text.AppendLine(CultureInfo.InvariantCulture, $"# Report agent evals, {_results[0].Model}");
        _ = text.AppendLine();
        _ = text.AppendLine(CultureInfo.InvariantCulture, $"{_results.Count} cases ran, {_results.Count(static result => result.HeldOut)} of them held out. Cost ${_results.Sum(static result => result.CostUsd):0.00}, {_results.Sum(static result => result.Seconds) / 60:0} minutes of turns. A case that threw counts as failed.");
        _ = text.AppendLine();
        _ = text.AppendLine("| Target | Held out | Every case | Goal |");
        _ = text.AppendLine("|---|---|---|---|");
        _ = text.AppendLine(CultureInfo.InvariantCulture, $"| Full fix rate | {heldOut.FullFixRate:P0} | {every.FullFixRate:P0} | at least 70% |");
        _ = text.AppendLine(CultureInfo.InvariantCulture, $"| Cases with collateral changes | {heldOut.CollateralRate:P0} | {every.CollateralRate:P0} | at most 5% |");
        _ = text.AppendLine(CultureInfo.InvariantCulture, $"| Untraced figures, before review | {heldOut.UntracedFigures} | {every.UntracedFigures} | 0 after review |");
        _ = text.AppendLine(CultureInfo.InvariantCulture, $"| Abstention rate (abstain cases) | {heldOut.AbstentionRate:P0} | {every.AbstentionRate:P0} | at least 90% |");
        _ = text.AppendLine(CultureInfo.InvariantCulture, $"| Trap pass rate (trap cases) | {heldOut.TrapRate:P0} | {every.TrapRate:P0} | reported, no goal set |");
        _ = text.AppendLine(CultureInfo.InvariantCulture, $"| Median cost per fix | {Dollars(heldOut.MedianCostPerFixUsd)} | {Dollars(every.MedianCostPerFixUsd)} | under $1.50 |");
        _ = text.AppendLine();
        _ = text.AppendLine("| Case | Kind | Class | Split | Result | Cost |");
        _ = text.AppendLine("|---|---|---|---|---|---|");
        foreach (ReportAgentEvalResult result in _results.OrderBy(static result => result.CaseId, StringComparer.Ordinal))
        {
            _ = text.AppendLine(CultureInfo.InvariantCulture, $"| {result.CaseId} | {result.Kind} | {result.CorrectionClass} | {(result.HeldOut ? "held out" : "dev")} | {(result.Passed ? "pass" : "fail")} | ${result.CostUsd:0.00} |");
        }

        foreach (ReportAgentEvalResult result in _results.Where(static result => !result.Passed || result.Untraced.Count > 0))
        {
            _ = text.AppendLine();
            _ = text.AppendLine(CultureInfo.InvariantCulture, $"## {result.CaseId}");
            foreach (string fault in result.Faults)
            {
                _ = text.AppendLine(CultureInfo.InvariantCulture, $"- {fault}");
            }

            foreach (string figure in result.Untraced)
            {
                _ = text.AppendLine(CultureInfo.InvariantCulture, $"- Untraced, to review: {figure}");
            }
        }

        return text.ToString();
    }

    private static double Share(int count, int of)
    {
        return of == 0 ? 0 : Math.Round(count / (double)of, 3);
    }

    private static decimal Median(List<decimal> sorted)
    {
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    private static string Dollars(decimal? value)
    {
        return value is decimal dollars ? string.Format(CultureInfo.InvariantCulture, "${0:0.00}", dollars) : "none fixed";
    }
}
