namespace IniaAi.WebApi.Contracts.Requests.WorkflowReports;

/// <summary>A message to Inia about a completed report.</summary>
public sealed record SendReportAgentMessageRequest
{
    /// <summary>What the analyst asks.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>The place in the report or in a run document the message points at; null for none.</summary>
    public ReportAgentPlaceRequest? Place { get; init; }

    /// <summary>
    /// An open set of Inia's proposed changes that this request adds to (Update it too), so the
    /// earlier request keeps one Accept; null for a request whose changes form their own set.
    /// </summary>
    public string? ProposalSetId { get; init; }
}

/// <summary>
/// The place a message points at: a paragraph of the report, or a page of one of the run's
/// documents, with the words the analyst selected there.
/// </summary>
public sealed record ReportAgentPlaceRequest
{
    /// <summary>A paragraph of this report. Give this or <see cref="DocumentId"/>, not both.</summary>
    public string? ParagraphId { get; init; }

    /// <summary>A document of this run, with <see cref="Page"/>.</summary>
    public string? DocumentId { get; init; }

    /// <summary>The page of <see cref="DocumentId"/>, counting from one.</summary>
    public int? Page { get; init; }

    /// <summary>The words or figure the analyst selected there.</summary>
    public string Quote { get; init; } = string.Empty;
}
