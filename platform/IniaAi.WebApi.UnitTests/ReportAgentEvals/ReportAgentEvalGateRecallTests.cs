using System.Globalization;
using System.Text.Json;
using IniaAi.Application.ReportAgent;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// The figure gate's recall on seeded restatements, the eval target that needs no model: each
/// item of <c>Data/gate-restatements.json</c> changes one paragraph or one workbook cell and seeds
/// another place of the report, and the gate's check (<see cref="StaleFigures.Find"/>) must find
/// the seeded place when it restates the replaced figure. Recall counts the restatements in a form
/// the gate claims to read; the by-design items (a rounding, a figure in words) are reported apart.
/// The target is 95%. A miss that is accepted is marked knownMiss with its reason, and counts
/// against the target; a look-alike the gate flags and that is accepted is marked knownFalseFinding. The test fails when the gate misses the target or any other restatement,
/// flags any other look-alike, or no longer does what a mark says (so the list stays true), and when it finds fewer than
/// <see cref="FOUND_FLOOR"/>, so a new knownMiss mark cannot hide a regression.
/// </summary>
public sealed class ReportAgentEvalGateRecallTests
{
    /// <summary>The restatements the gate finds today. Raise it when the gate finds more; never lower it to pass.</summary>
    private const int FOUND_FLOOR = 83;

    private const double RECALL_TARGET = 0.95;
    private const string CHANGED = "p-changed";
    private const string SEEDED = "p-seeded";
    private const string CELL = "Inputs!B5";

    [Fact]
    public void TheGate_FindsEverySeededRestatement_ButItsKnownMisses()
    {
        IReadOnlyList<GateRestatement> items = Read();
        List<GateRestatement> counted = [.. items.Where(static item => item.Stale && item.ByDesign is null)];
        List<string> faults = [];
        int found = 0;
        foreach (GateRestatement item in items.Where(static item => item.ByDesign is null))
        {
            bool finds = Finds(item);
            if (item.Stale && finds)
            {
                found++;
            }

            if (item.Stale && !finds && item.KnownMiss is null)
            {
                faults.Add($"The gate misses {item.Id}, which it used to find.");
            }
            else if (item.Stale && finds && item.KnownMiss is not null)
            {
                faults.Add($"The gate now finds {item.Id}; take its knownMiss out of gate-restatements.json and raise FOUND_FLOOR.");
            }
            else if (!item.Stale && !finds && item.KnownFalseFinding is not null)
            {
                faults.Add($"The gate no longer flags {item.Id}; take its knownFalseFinding out of gate-restatements.json.");
            }
            else if (!item.Stale && finds && item.KnownFalseFinding is null)
            {
                faults.Add($"The gate flags {item.Id}, which states a different figure.");
            }
        }

        if (found < FOUND_FLOOR)
        {
            faults.Add($"The gate finds {found} restatements, fewer than the {FOUND_FLOOR} it found before.");
        }

        double recall = found / (double)counted.Count;
        if (recall < RECALL_TARGET)
        {
            faults.Add(string.Format(CultureInfo.InvariantCulture, "The gate finds {0:P1} of the restatements, under the target of {1:P0}.", recall, RECALL_TARGET));
        }

        IEnumerable<string> byDesign = items.Where(static item => item.ByDesign is not null)
            .Select(item => $"{item.Id} {(Finds(item) ? "found" : "missed")}");
        TestContext.Current.TestOutputHelper?.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "Recall {0:P1} ({1} of {2}); the target is {3:P0}. By design, not counted: {4}.",
            recall,
            found,
            counted.Count,
            RECALL_TARGET,
            string.Join(", ", byDesign)));

        Assert.True(faults.Count == 0, string.Join('\n', faults));
    }

    private static bool Finds(GateRestatement item)
    {
        ReportTextPlace changed = new(CHANGED, "Changed", false, [StaleFigures.Text(item.Change.Old)]);
        ReportTextPlace seeded = new(SEEDED, "Seeded", item.Place.IsTable, item.Place.IsTable ? item.Place.Texts : [.. item.Place.Texts.Select(StaleFigures.Text)]);
        return StaleFigures.Find([changed, seeded], Changes(item)).Exists(static figure => figure.ParagraphId == SEEDED);
    }

    private static List<TextChange> Changes(GateRestatement item)
    {
        return item.Change.IsCellValue
            ? [
                new TextChange(CELL, item.Change.Old, item.Change.New) { IsCellValue = true },
                new TextChange(CELL, item.Change.ShownOld, item.Change.ShownNew ?? string.Empty) { IsCellShown = true, Label = item.Change.Label },
            ]
            : [new TextChange(CHANGED, item.Change.Old, item.Change.New)];
    }

    private static IReadOnlyList<GateRestatement> Read()
    {
        string path = Path.Combine(ReportAgentEvalData.Root, ReportAgentEvalData.GATE_RESTATEMENTS);
        return JsonSerializer.Deserialize<GateRestatements>(File.ReadAllText(path), ReportAgentEvalData.Json)!.Items;
    }
}

#pragma warning disable CA1812 // Instantiated by System.Text.Json when the corpus is read
internal sealed record GateRestatements(string Description, IReadOnlyList<GateRestatement> Items);

/// <param name="Stale">True when <see cref="Place"/> restates the figure the change replaced.</param>
/// <param name="KnownMiss">Why the gate misses this restatement today; null when it finds it.</param>
/// <param name="KnownFalseFinding">Why the gate may flag this look-alike; null when it must not.</param>
/// <param name="ByDesign">Why this restatement is in a form the gate does not claim to read; recall does not count it.</param>
internal sealed record GateRestatement(string Id, SeededChange Change, SeededPlace Place, bool Stale, string? KnownMiss = null, string? ByDesign = null, string? KnownFalseFinding = null);

/// <param name="ShownOld">For a cell: its old value as its number format shows it, which the workbook gate checks beside the stored value.</param>
/// <param name="Label">For a cell: the label of its row, beside which a short figure counts.</param>
internal sealed record SeededChange(string Old, string New, bool IsCellValue = false, string? ShownOld = null, string? ShownNew = null, string? Label = null);

internal sealed record SeededPlace(IReadOnlyList<string> Texts, bool IsTable = false);
#pragma warning restore CA1812
