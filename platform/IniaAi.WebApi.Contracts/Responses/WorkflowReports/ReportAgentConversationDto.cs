namespace IniaAi.WebApi.Contracts.Responses.WorkflowReports;

/// <summary>One of the caller's conversations with Inia about a report, which nobody else reads.</summary>
public sealed record ReportAgentConversationDto
{
    /// <summary>The conversation's id.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>The report's run.</summary>
    public string ExecutionId { get; init; } = string.Empty;

    /// <summary>Whether Inia takes messages on this deployment.</summary>
    public bool Enabled { get; init; }

    /// <summary>The messages, oldest first.</summary>
    public IReadOnlyList<ReportAgentTurnDto> Turns { get; init; } = [];
}

/// <summary>One of the caller's conversations with Inia about a report, as the list of them shows it.</summary>
public sealed record ReportAgentConversationSummaryDto
{
    /// <summary>The conversation's id, which reads it, sends to it and stops its messages.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>The first message of the conversation; null before its first message.</summary>
    public string? FirstMessage { get; init; }

    /// <summary>How many messages the conversation holds.</summary>
    public int MessageCount { get; init; }

    /// <summary>When the conversation was started.</summary>
    public DateTime StartedAt { get; init; }

    /// <summary>Whether a message of the conversation waits or runs.</summary>
    public bool Answering { get; init; }
}

/// <summary>One message to Inia and its answer.</summary>
public sealed record ReportAgentTurnDto
{
    /// <summary>The message's id.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>The message's position in the conversation, counting from one.</summary>
    public int Number { get; init; }

    /// <summary>What the analyst asked.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>The place the message pointed at; null for none.</summary>
    public ReportAgentPlaceDto? Place { get; init; }

    /// <summary><c>waiting</c>, <c>running</c>, <c>completed</c>, <c>failed</c>, <c>cancelled</c>, <c>stoppedAtCap</c> or <c>refused</c>.</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>Why the message did not complete, in plain words; null when it completed or is in flight.</summary>
    public string? Reason { get; init; }

    /// <summary>Inia's answer as Markdown, with no link, image or HTML.</summary>
    public string? Answer { get; init; }

    /// <summary>The answer's page citations, in the order they appear.</summary>
    public IReadOnlyList<ReportAgentCitationDto> Citations { get; init; } = [];

    /// <summary>What Inia is doing now, or did last, in plain words; null before it starts.</summary>
    public string? Step { get; init; }

    /// <summary>
    /// What Inia did, oldest first, in plain words that name a document and page but never a
    /// path, a command or what Inia read: the steps so far while the message runs, all of them
    /// once it ends. Empty before Inia starts.
    /// </summary>
    public IReadOnlyList<string> Steps { get; init; } = [];

    /// <summary>
    /// The conversation's draft of Inia's changes that this message opened or joined; null when
    /// there was none or Inia is still working.
    /// </summary>
    public ReportProposalSetDto? ProposalSet { get; init; }

    /// <summary>When the message was sent.</summary>
    public DateTime CreatedAt { get; init; }

    /// <summary>When the message completed, failed or stopped; null while it waits or runs.</summary>
    public DateTime? CompletedAt { get; init; }
}

/// <summary>The place a message pointed at, named as the analyst sees it.</summary>
public sealed record ReportAgentPlaceDto
{
    /// <summary>The paragraph of the report; null when the place is a document page.</summary>
    public string? ParagraphId { get; init; }

    /// <summary>The title of the paragraph's section.</summary>
    public string? Section { get; init; }

    /// <summary>The paragraph's subheading.</summary>
    public string? Subheading { get; init; }

    /// <summary>The run document; null when the place is a paragraph.</summary>
    public string? DocumentId { get; init; }

    /// <summary>The document's file name.</summary>
    public string? Document { get; init; }

    /// <summary>The page of the document, counting from one.</summary>
    public int? Page { get; init; }

    /// <summary>The words or figure the analyst selected.</summary>
    public string Quote { get; init; } = string.Empty;
}

/// <summary>
/// One citation of an answer: the words as the answer prints them, and the page they resolve to
/// when the quoted line is on it. An unresolved citation stays plain text.
/// </summary>
public sealed record ReportAgentCitationDto
{
    /// <summary>The citation as the answer prints it.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>The line the citation quotes.</summary>
    public string Quote { get; init; } = string.Empty;

    /// <summary>The document as the citation names it.</summary>
    public string Document { get; init; } = string.Empty;

    /// <summary>The page of the file the citation names.</summary>
    public int Page { get; init; }

    /// <summary>The run document the citation resolved to; null when it did not resolve.</summary>
    public string? DocumentId { get; init; }

    /// <summary>The page the quoted line was found on; null when it was not found.</summary>
    public string? PageId { get; init; }

    /// <summary>The page number of <see cref="PageId"/>.</summary>
    public int? PageNumber { get; init; }
}

/// <summary>
/// The changes Inia proposed in a conversation, its draft while open, which the analyst accepts or
/// discards whole.
/// </summary>
public sealed record ReportProposalSetDto
{
    /// <summary>The set's id.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary><c>open</c>, <c>accepted</c>, <c>discarded</c>, <c>stale</c> or <c>restored</c>.</summary>
    public string State { get; init; } = string.Empty;

    /// <summary>
    /// Why a stale set can no longer be accepted: <c>handEdit</c>, <c>restore</c>, <c>otherSet</c> or
    /// <c>paragraphChanged</c> (Accept found a paragraph moved from the text Inia first worked on);
    /// null unless the set is stale.
    /// </summary>
    public string? StaleReason { get; init; }

    /// <summary>The version to send with Accept, so the set accepted is the set shown.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>What the set changes in a few words, such as "1 paragraph".</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>A warning Accept must confirm; null when there is none.</summary>
    public string? HeadlineWarning { get; init; }

    /// <summary>
    /// One sentence for the analyst when a place of the report still states a figure the set
    /// replaces, or, after an Undo, a figure the Undo replaced; null when none does.
    /// </summary>
    public string? FigureNotice { get; init; }

    /// <summary>
    /// True when a message that wrote one of the changes ended before Inia finished, so the set
    /// cannot be accepted until a later message proposes those changes again.
    /// </summary>
    public bool Incomplete { get; init; }

    /// <summary>The changes, in report order.</summary>
    public IReadOnlyList<ReportProposalItemDto> Items { get; init; } = [];
}

/// <summary>One change of a set: where it is, the text before and after, and Inia's explanation.</summary>
public sealed record ReportProposalItemDto
{
    /// <summary>The change's id.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary><c>paragraph</c> or <c>workbook</c>.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>The paragraph the change rewrites.</summary>
    public string ParagraphId { get; init; } = string.Empty;

    /// <summary>The title of the paragraph's section.</summary>
    public string? Section { get; init; }

    /// <summary>The paragraph's subheading.</summary>
    public string? Subheading { get; init; }

    /// <summary>The paragraph's text when Inia proposed the change.</summary>
    public string? OldText { get; init; }

    /// <summary>The text Inia proposes.</summary>
    public string NewText { get; init; } = string.Empty;

    /// <summary>What Inia changed and why.</summary>
    public string Explanation { get; init; } = string.Empty;

    /// <summary>Where each figure the change adds comes from.</summary>
    public IReadOnlyList<ReportProposalSourceDto> Sources { get; init; } = [];
}

/// <summary>Where a figure a change adds comes from: a page of a run document, or the analyst (From you).</summary>
public sealed record ReportProposalSourceDto
{
    /// <summary>The figure as the new text writes it.</summary>
    public string Figure { get; init; } = string.Empty;

    /// <summary>True when the analyst gave the figure in the conversation.</summary>
    public bool FromYou { get; init; }

    /// <summary>The document's name; null for a figure from the analyst.</summary>
    public string? Document { get; init; }

    /// <summary>The page of the document's file; null for a figure from the analyst.</summary>
    public int? Page { get; init; }
}
