namespace IniaAi.WebApi.Contracts.Requests.WorkflowReports;

/// <summary>A message to Inia about a completed report.</summary>
public sealed record SendReportAgentMessageRequest
{
    /// <summary>What the analyst asks.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>The place in the report or in a run document the message points at; null for none.</summary>
    public ReportAgentPlaceRequest? Place { get; init; }

    /// <summary>
    /// Optional: the conversation's open draft of Inia's changes. The message joins the open draft
    /// whether or not it names it; a named set that is not the open draft is refused.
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
