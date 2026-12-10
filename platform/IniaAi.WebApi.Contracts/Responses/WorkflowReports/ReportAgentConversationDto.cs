namespace IniaAi.WebApi.Contracts.Responses.WorkflowReports;

/// <summary>A report's conversation with Inia, shared by everyone who may read the report.</summary>
public sealed record ReportAgentConversationDto
{
    /// <summary>The report's run.</summary>
    public string ExecutionId { get; init; } = string.Empty;

    /// <summary>Whether Inia takes messages on this deployment.</summary>
    public bool Enabled { get; init; }

    /// <summary>The messages, oldest first.</summary>
    public IReadOnlyList<ReportAgentTurnDto> Turns { get; init; } = [];
}

/// <summary>One message to Inia and its answer.</summary>
public sealed record ReportAgentTurnDto
{
    /// <summary>The message's id.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>The message's position in the conversation, counting from one.</summary>
    public int Number { get; init; }

    /// <summary>The user who sent the message.</summary>
    public string SenderId { get; init; } = string.Empty;

    /// <summary>The sender's name; their id when the user no longer exists.</summary>
    public string SenderName { get; init; } = string.Empty;

    /// <summary>What the analyst asked.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>The place the message pointed at; null for none.</summary>
    public ReportAgentPlaceDto? Place { get; init; }

    /// <summary><c>waiting</c>, <c>running</c>, <c>completed</c>, <c>failed</c>, <c>cancelled</c>, <c>stoppedAtCap</c> or <c>refused</c>.</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>Why the message did not complete, in plain words; null when it completed or is in flight.</summary>
    public string? Reason { get; init; }

    /// <summary>
    /// The name of the user of this organization who stopped a <c>cancelled</c> message, the sender
    /// or an admin; null for every other message, and when that user is not of the organization or
    /// no longer exists.
    /// </summary>
    public string? StoppedBy { get; init; }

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
