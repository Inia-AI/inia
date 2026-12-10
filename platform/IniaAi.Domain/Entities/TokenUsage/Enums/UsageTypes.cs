using System.Collections.Frozen;

namespace IniaAi.Domain.Entities.TokenUsage.Enums;

/// <summary>The groups of <see cref="UsageType"/> that totals and costs read.</summary>
public static class UsageTypes
{
    /// <summary>A model call of any kind. A new model usage type is added here by name.</summary>
    public static FrozenSet<UsageType> Llm { get; } = new[]
    {
        UsageType.LlmBlockExecution,
        UsageType.LlmOverviewGeneration,
        UsageType.LlmOcrTextEnhancement,
        UsageType.LlmOcrMarkdownFormatting,
        UsageType.LlmClassification,
        UsageType.LlmReconciliation,
        UsageType.LlmRagFiltering,
        UsageType.LlmEntityClassification,
        UsageType.LlmSpreadsheetAnalysis,
        UsageType.LlmGraphQuery,
        UsageType.LlmContentRefinement,
        UsageType.LlmOcrTranscription,
        UsageType.LlmOcrFidelityJudge,
        UsageType.LlmAgentRun,
        UsageType.LlmValidationExtraction,
        UsageType.LlmValidationJudge,
        UsageType.LlmIntakeScreening,
        UsageType.LlmScreeningBacktest,
        UsageType.LlmEditorAgentChat,
        UsageType.LlmReportAgentChat,
    }.ToFrozenSet();

    /// <summary>
    /// Usage recorded against a run after it finished, which is not part of the run's cost:
    /// Inia's messages on its report. A query reads this list; code in memory calls <see cref="CountsTowardRun"/>.
    /// </summary>
    public static IReadOnlyList<UsageType> AfterTheRun { get; } = [UsageType.LlmReportAgentChat];

    /// <summary>Whether usage of <paramref name="usageType"/> on a run counts toward the run's cost and totals.</summary>
    public static bool CountsTowardRun(UsageType usageType)
    {
        return !AfterTheRun.Contains(usageType);
    }
}
