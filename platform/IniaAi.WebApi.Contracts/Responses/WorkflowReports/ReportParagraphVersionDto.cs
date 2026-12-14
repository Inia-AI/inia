namespace IniaAi.WebApi.Contracts.Responses.WorkflowReports;

/// <summary>One version of a report paragraph's text in its History, and the write that made it.</summary>
public sealed record ReportParagraphVersionDto
{
    /// <summary>The version's number: 1 is the original text, and each change of the text adds one.</summary>
    public int Number { get; init; }

    /// <summary>
    /// What made the version: <c>original</c> (the run's text), <c>earliest</c> (the earliest text
    /// kept, which may hold a hand edit made before revisions were kept), <c>hand</c> (a hand edit),
    /// <c>accept</c> (an accepted set of Inia's), <c>undo</c> (the Undo of one) or <c>restore</c> (a
    /// restore from History).
    /// </summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>The name of the user who made it; null for the original text, or a user no longer found.</summary>
    public string? By { get; init; }

    /// <summary>When it was made, in UTC; for the original text, when the run wrote the paragraph.</summary>
    public DateTime At { get; init; }

    /// <summary>The paragraph's text in this version.</summary>
    public string Content { get; init; } = string.Empty;

    /// <summary>For an accepted set, the analyst's request to Inia that led to it; otherwise null.</summary>
    public string? Request { get; init; }

    /// <summary>For a restore, the number of the version it made current; otherwise null.</summary>
    public int? RestoredVersion { get; init; }

    /// <summary>
    /// For a restore, one sentence for the analyst when another place of the report still stated a
    /// figure the restore replaced; otherwise null.
    /// </summary>
    public string? FigureNotice { get; init; }

    /// <summary>True for the paragraph's current text, the newest version.</summary>
    public bool Current { get; init; }
}
