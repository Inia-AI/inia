using IniaAi.Configuration.Enums.Common;

namespace IniaAi.Configuration.Platform;

public class IniaAiSettings
{
    public int MaxFileSizeMb { get; set; } = 100;

    public int BatchSizeForEmbeddings { get; set; } = 50;

    public int? LlmMaxDegreeOfParallelism { get; set; }

    public ModelTier SummarizationModelType { get; set; } = ModelTier.Basic;

    public string NoDataForPlaceHolderText { get; set; } = "No data available";

    public int MaxConcurrentJobs { get; set; } = 6;

    public int MaxRetriesForTopicsGeneration { get; set; } = 3;

    public int WordCountPerPage { get; set; } = 250;

    /// <summary>
    /// The longest a pass waits, in minutes, for another run to finish processing a document they
    /// share; a run that waits longer stops before its blocks. Zero or less waits without a limit.
    /// </summary>
    public int DocumentProcessingWaitMinutes { get; set; } = 30;

    /// <summary>
    /// The most items one loop may run over; empty for no limit. Each item runs every block inside the
    /// loop, so this bounds the model calls one run can make.
    /// </summary>
    public int? MaxLoopItems { get; set; }
}
