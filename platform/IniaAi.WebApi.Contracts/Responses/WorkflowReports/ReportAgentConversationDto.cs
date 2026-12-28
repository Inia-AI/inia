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
    /// What the analyst should check: a sentence when a place of the report still states a figure the
    /// set replaces, or, after an Undo, a figure the Undo replaced, and a sentence for each workbook
    /// that stores figures the final recalculation could not confirm; null when there is none.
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

/// <summary>
/// One change of a set: for a paragraph, where it is, the text before and after, and Inia's
/// explanation; for a workbook, the workbook, its cells and Inia's explanation.
/// </summary>
public sealed record ReportProposalItemDto
{
    /// <summary>The change's id.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary><c>paragraph</c> or <c>workbook</c>.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>The paragraph the change rewrites; empty for a workbook.</summary>
    public string ParagraphId { get; init; } = string.Empty;

    /// <summary>The title of the paragraph's section.</summary>
    public string? Section { get; init; }

    /// <summary>The paragraph's subheading.</summary>
    public string? Subheading { get; init; }

    /// <summary>The paragraph's text when Inia proposed the change.</summary>
    public string? OldText { get; init; }

    /// <summary>The text Inia proposes; empty for a workbook.</summary>
    public string NewText { get; init; } = string.Empty;

    /// <summary>What Inia changed and why.</summary>
    public string Explanation { get; init; } = string.Empty;

    /// <summary>Where each figure the change adds comes from.</summary>
    public IReadOnlyList<ReportProposalSourceDto> Sources { get; init; } = [];

    /// <summary>The workbook change; null for a paragraph.</summary>
    public ReportProposalWorkbookDto? Workbook { get; init; }
}

/// <summary>
/// A workbook Inia proposes to change: the run's output workbook, the cells Inia changed, the
/// formula results that moved, and the checked file, which downloads through the file route
/// before Accept.
/// </summary>
public sealed record ReportProposalWorkbookDto
{
    /// <summary>The run's output workbook the change starts from.</summary>
    public string DocumentId { get; init; } = string.Empty;

    /// <summary>The workbook's file name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The paragraphs that quote a changed cell or a moved result, as Inia named them.</summary>
    public IReadOnlyList<string> ParagraphIds { get; init; } = [];

    /// <summary>True once the end of a round of Inia's checked the file.</summary>
    public bool Checked { get; init; }

    /// <summary>True when the file passed the check, so <see cref="PendingDocumentId"/> holds it.</summary>
    public bool Passed { get; init; }

    /// <summary>
    /// True when the platform recalculated the file after Inia stopped. While false, the moved
    /// results are the stored results of Inia's file.
    /// </summary>
    public bool Recalculated { get; init; }

    /// <summary>The checked file, for <c>GET api/v1/files/{id}</c>; null until a check passes.</summary>
    public string? PendingDocumentId { get; init; }

    /// <summary>Each changed cell with its value and formula before and after; before a check, only the cells Inia listed.</summary>
    public IReadOnlyList<ReportProposalCellDto> Cells { get; init; } = [];

    /// <summary>How many formula results moved in all; when it is more than <see cref="MovedResults"/> holds, the rest are only counted.</summary>
    public int MovedResultCount { get; init; }

    /// <summary>Each formula cell Inia did not list whose result moved, the first 200 of <see cref="MovedResultCount"/>.</summary>
    public IReadOnlyList<ReportProposalCellDto> MovedResults { get; init; } = [];

    /// <summary>
    /// The moved results an analyst reads first: the cells the workbook's template marks as outcomes, then the rows its
    /// labels name as a credit measure, such as debt service cover, a covenant, leverage or a rating. They are read past the
    /// limit of <see cref="MovedResults"/>, so some are in both lists and some only here. Empty when none moved, and for a
    /// change checked before this list existed.
    /// </summary>
    public IReadOnlyList<ReportProposalCellDto> KeyResults { get; init; } = [];

    /// <summary>The filled cells that stand before each cell Inia filled, up to three in its row, so a new column can be shown beside the ones it follows.</summary>
    public IReadOnlyList<ReportProposalBesideCellDto> Beside { get; init; } = [];

    /// <summary>Each cell the recalculation cannot calculate, which keeps the result it stores; the analyst sees it marked.</summary>
    public IReadOnlyList<ReportProposalKeptCellDto> KeptCells { get; init; } = [];

    /// <summary>
    /// Each line this workbook puts in the set's <see cref="ReportProposalSetDto.HeadlineWarning"/>, one warning each: a
    /// moved outcome cell, an outcome cell that could not be confirmed, a moved cell no changed cell feeds, or a recalculation that did not run. Empty when it puts none.
    /// </summary>
    public IReadOnlyList<string> Headline { get; init; } = [];
}

/// <summary>A cell the change leaves as it is, with its value as it shows it.</summary>
public sealed record ReportProposalBesideCellDto
{
    /// <summary>The cell with its sheet, such as <c>Model!G5</c>.</summary>
    public string Cell { get; init; } = string.Empty;

    /// <summary>The value as the cell shows it.</summary>
    public string Shown { get; init; } = string.Empty;

    /// <summary>The heading of the cell's column; null when the sheet gives none.</summary>
    public string? Column { get; init; }
}

/// <summary>A cell the recalculation cannot calculate: the value it keeps, as it shows it, and what the recalculation made of it, such as <c>#NAME?</c>.</summary>
public sealed record ReportProposalKeptCellDto
{
    /// <summary>The cell with its sheet, such as <c>Ratios!E2</c>.</summary>
    public string Cell { get; init; } = string.Empty;

    /// <summary>The value the cell keeps, as it shows it.</summary>
    public string Value { get; init; } = string.Empty;

    /// <summary>What the recalculation made of the cell, such as <c>#NAME?</c>.</summary>
    public string Calculated { get; init; } = string.Empty;
}

/// <summary>A cell of a workbook change, as <c>Sheet!A1</c>, with the value and formula it stores before and after.</summary>
public sealed record ReportProposalCellDto
{
    /// <summary>The cell with its sheet, such as <c>Inputs!B7</c>.</summary>
    public string Cell { get; init; } = string.Empty;

    /// <summary>The value the cell stored before, as text; null when it was empty.</summary>
    public string? OldValue { get; init; }

    /// <summary>The value the cell stores after, as text; null when it is empty.</summary>
    public string? NewValue { get; init; }

    /// <summary>The cell's formula before; null when it held none.</summary>
    public string? OldFormula { get; init; }

    /// <summary>The cell's formula after; null when it holds none.</summary>
    public string? NewFormula { get; init; }

    /// <summary>The value before as the cell shows it, such as 18.4%; null when the cell was empty, before the file is checked, and for a change checked before the platform kept it.</summary>
    public string? OldShown { get; init; }

    /// <summary>The value after as the cell shows it; null when the cell is empty, and where <see cref="OldShown"/> is not known.</summary>
    public string? NewShown { get; init; }

    /// <summary>
    /// The label of the cell's row, such as <c>Revenue</c>: the leftmost text before the cell in its row, or the readable text
    /// after it when that is an internal key such as <c>is_revenue</c>; null when the row has none.
    /// </summary>
    public string? Row { get; init; }

    /// <summary>The heading of the cell's column as the sheet shows it, such as <c>FY2026</c>; null when the sheet gives no clear one.</summary>
    public string? Column { get; init; }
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
