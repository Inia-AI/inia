using IniaAi.AiConnection.Common;
using IniaAi.Common.Extensions;
using IniaAi.Configuration.Enums.Anthropic;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>The baseline stamp describes Inia's instructions as the code has them, whether or not it holds results, and any results are of Inia's own model.</summary>
public sealed class ReportAgentEvalBaselineTests
{
    private const string STAMPED = """
        {
          "description": "A stamp for the test.",
          "instructionsSha256": "{sha}",
          "measured": {
            "platformVersion": "2.3.0",
            "runtimeVersion": "0.4.0",
            "model": "us.anthropic.claude-sonnet-5-5",
            "measuredAt": "2026-12-18T10:00:00+00:00",
            "cases": 20,
            "heldOutCases": 5,
            "results": { "fullFixRate": 0.75, "collateralRate": 0.05, "untracedFigures": 0, "abstentionRate": 0.9, "trapRate": 1.0, "medianCostPerFixUsd": 0.62 }
          }
        }
        """;

    [Fact]
    public void TheCheckedInBaseline_DescribesTheCurrentInstructions()
    {
        ReportAgentEvalBaseline baseline = ReportAgentEvalBaseline.Read();

        string? stale = baseline.StaleAgainst(ReportAgentEvalBaseline.CurrentInstructionsSha256(), ReportAgentEvalBaseline.IniaModel);

        Assert.True(stale is null, stale);
    }

    [Fact]
    public void AStamp_OnTheCurrentInstructions_IsCurrent()
    {
        string sha = ReportAgentEvalBaseline.CurrentInstructionsSha256();

        ReportAgentEvalBaseline baseline = ReportAgentEvalBaseline.Read(STAMPED.Replace("{sha}", sha, StringComparison.Ordinal));

        Assert.Null(baseline.StaleAgainst(sha, ReportAgentEvalBaseline.IniaModel));
        Assert.Equal(0.75, baseline.Measured!.Results.FullFixRate);
    }

    [Fact]
    public void AStamp_OnOtherInstructions_IsStale()
    {
        ReportAgentEvalBaseline baseline = ReportAgentEvalBaseline.Read(STAMPED.Replace("{sha}", new string('0', 64), StringComparison.Ordinal));

        string? stale = baseline.StaleAgainst(ReportAgentEvalBaseline.CurrentInstructionsSha256(), ReportAgentEvalBaseline.IniaModel);

        Assert.NotNull(stale);
        Assert.StartsWith($"Data/baseline.json describes Inia's instructions {new string('0', 64)}", stale, StringComparison.Ordinal);
    }

    [Fact]
    public void AStamp_MeasuredOnAnotherModel_IsStale_WhateverItsInstructions()
    {
        string sha = ReportAgentEvalBaseline.CurrentInstructionsSha256();
        ReportAgentEvalBaseline baseline = ReportAgentEvalBaseline.Read(STAMPED.Replace("{sha}", sha, StringComparison.Ordinal));

        string? stale = baseline.StaleAgainst(sha, "another-model");

        Assert.StartsWith("Data/baseline.json holds results measured on us.anthropic.claude-sonnet-5-5, and Inia runs on another-model.", stale, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLiveRun_RunsOnIniasModel_WhenNoneIsNamed()
    {
        Assert.Equal(ReportAgentEvalBaseline.IniaModel, ModelIdNormalizer.Normalize(ReportAgentEvalLiveTests.DefaultModel));
        Assert.Contains(ReportAgentEvalLiveTests.DefaultModel, Enum.GetValues<AiModel>().Select(static model => model.GetEnumMember()));
    }

    [Fact]
    public void AStampWithNoResults_OnOtherInstructions_IsStale()
    {
        ReportAgentEvalBaseline baseline = ReportAgentEvalBaseline.Read(
            $$"""{ "description": "No run yet.", "instructionsSha256": "{{new string('0', 64)}}", "measured": null }""");

        Assert.NotNull(baseline.StaleAgainst(ReportAgentEvalBaseline.CurrentInstructionsSha256(), ReportAgentEvalBaseline.IniaModel));
    }
}
