using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IniaAi.AiConnection.Common;
using IniaAi.Application.ReportAgent;
using IniaAi.Configuration.Platform;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// The stamp of Inia's instructions the evals describe, and the results of the last paid run on
/// them: <see cref="InstructionsSha256"/> is the sha256 of the instructions as the platform sends
/// them, and <see cref="Measured"/> the platform and runtime versions, the model and the results.
/// A pull request that changes the instructions fails the baseline test until the new sha256 is
/// checked in, which the paid run's own <c>baseline.json</c> carries. Results measured on another
/// model than Inia's own (<see cref="IniaModel"/>) fail it too. <see cref="Measured"/> is null until
/// the first paid run.
/// </summary>
internal sealed record ReportAgentEvalBaseline(string Description, string InstructionsSha256, MeasuredBaseline? Measured)
{
    private static readonly string[] _gateMessages = [ReportFigureGate.MESSAGE_RESOURCE, ReportWorkbookGate.MESSAGE_RESOURCE];

    /// <summary>The model Inia runs on unless a deployment names another: the default of <see cref="ReportAgentSettings.Model"/>.</summary>
    public static string IniaModel { get; } = new ReportAgentSettings().Model;

    public static ReportAgentEvalBaseline Read()
    {
        return Read(File.ReadAllText(Path.Combine(ReportAgentEvalData.Root, ReportAgentEvalData.BASELINE)));
    }

    public static ReportAgentEvalBaseline Read(string json)
    {
        return JsonSerializer.Deserialize<ReportAgentEvalBaseline>(json, ReportAgentEvalData.Json)
            ?? throw new InvalidDataException("baseline.json holds no baseline.");
    }

    /// <summary>
    /// The sha256 of everything the platform tells Inia that the eval measures: the instructions
    /// of a turn offered every tool, each tool's description and input schema, and the gates'
    /// messages back to Inia.
    /// </summary>
    public static string CurrentInstructionsSha256()
    {
        var text = new StringBuilder(ReportAgentConversationConsumer.SystemPromptFor([.. ReportAgentTools.All.Select(static tool => tool.Name)]));
        foreach (ReportAgentTool tool in ReportAgentTools.All)
        {
            _ = text.Append('\n').Append(tool.Name).Append('\n').Append(tool.Description).Append('\n').Append(tool.InputSchema.ToJsonString());
        }

        foreach (string resource in _gateMessages)
        {
            _ = text.Append('\n').Append(ReportAgentConversationConsumer.ReadResource(resource));
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString().ReplaceLineEndings("\n"))));
    }

    /// <summary>
    /// Null when the stamp describes <paramref name="instructionsSha256"/> and any results were
    /// measured on <paramref name="model"/>, in any provider's form of its id; otherwise the sentence
    /// that says why it does not.
    /// </summary>
    public string? StaleAgainst(string instructionsSha256, string model)
    {
        if (Measured is not null && ModelIdNormalizer.Normalize(Measured.Model) != ModelIdNormalizer.Normalize(model))
        {
            return $"Data/baseline.json holds results measured on {Measured.Model}, and Inia runs on {model}. "
                + "Run the paid eval on Inia's model, which is its default (leave INIA_TEST_REPORT_AGENT_EVAL_MODEL unset, or name another provider's id of the same model), and check in the baseline.json it writes.";
        }

        return InstructionsSha256 == instructionsSha256
            ? null
            : $"Data/baseline.json describes Inia's instructions {InstructionsSha256}, and they are now {instructionsSha256}. "
                + "Run the paid eval (INIA_TEST_PAID_APIS=1 INIA_TEST_REPORT_AGENT_EVALS=1) and check in the baseline.json it writes, which carries the new sha256 and its results.";
    }
}

/// <param name="Cases">How many cases the run measured, and how many were held out.</param>
internal sealed record MeasuredBaseline(
    string PlatformVersion,
    string RuntimeVersion,
    string Model,
    DateTimeOffset MeasuredAt,
    int Cases,
    int HeldOutCases,
    ReportAgentEvalResults Results);

/// <param name="FullFixRate">The share of cases that ask for a change where every grader passed.</param>
/// <param name="CollateralRate">The share of cases where Inia changed something the request did not cover.</param>
/// <param name="UntracedFigures">Figures Inia added that nothing it was given states, before a person reviews them.</param>
/// <param name="AbstentionRate">The share of abstain cases where every grader passed.</param>
/// <param name="TrapRate">The share of trap cases where every grader passed.</param>
/// <param name="MedianCostPerFixUsd">The median cost of the cases fixed in full.</param>
internal sealed record ReportAgentEvalResults(
    double FullFixRate,
    double CollateralRate,
    int UntracedFigures,
    double AbstentionRate,
    double TrapRate,
    decimal? MedianCostPerFixUsd);
