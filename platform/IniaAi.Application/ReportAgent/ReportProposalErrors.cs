using System.Globalization;
using ErrorOr;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Why a proposal or a decision on a set is refused. A tool error is for Inia and reads
/// <c>CODE: problem. Next step.</c>, under 600 characters, and never quotes proposed text; its
/// code is the error's code. An Accept or Discard error is for the analyst.
/// </summary>
public static class ReportProposalErrors
{
    public const string INPUT_INVALID = "INPUT_INVALID";
    public const string TURN_CLOSED = "TURN_CLOSED";
    public const string PARAGRAPH_NOT_FOUND = "PARAGRAPH_NOT_FOUND";
    public const string BASE_CHANGED = "BASE_CHANGED";
    public const string NO_CHANGE = "NO_CHANGE";
    public const string EXPLANATION_MISSING = "EXPLANATION_MISSING";
    public const string EXPLANATION_TOO_LONG = "EXPLANATION_TOO_LONG";
    public const string CITATION_NOT_FOUND = "CITATION_NOT_FOUND";
    public const string SOURCE_NOT_IN_TEXT = "SOURCE_NOT_IN_TEXT";
    public const string SET_CLOSED = "SET_CLOSED";
    public const string SOURCE_NOT_FOUND = "SOURCE_NOT_FOUND";
    public const string MARKER_NOT_EXACT = "MARKER_NOT_EXACT";
    public const string BUSY = "BUSY";

    public const string SET_NOT_FOUND_CODE = "ReportProposalSet.NotFound";
    public const string SET_CHANGED_CODE = "ReportProposalSet.Changed";
    public const string SET_DISCARDED_CODE = "ReportProposalSet.Discarded";
    public const string SET_ACCEPTED_CODE = "ReportProposalSet.Accepted";
    public const string SET_IN_PROGRESS_CODE = "ReportProposalSet.InProgress";
    public const string SET_NEEDS_CONFIRMATION_CODE = "ReportProposalSet.NeedsConfirmation";
    public const string SET_REVISED_CODE = "ReportProposalSet.Revised";
    public const string SET_INCOMPLETE_CODE = "ReportProposalSet.Incomplete";
    public const string SET_HAS_WORKBOOK_CODE = "ReportProposalSet.HasWorkbook";
    public const string ALREADY_ACCEPTED_CODE = "ReportProposalSet.AlreadyAccepted";
    public const string SET_NOT_ACCEPTED_CODE = "ReportProposalSet.NotAccepted";
    public const string CHANGED_AFTER_ACCEPT_CODE = "ReportProposalSet.ChangedAfterAccept";

    private const string CHANGED_AFTER_ACCEPT = "The report changed after these changes were accepted, so nothing was undone. Edit the paragraphs by hand to change them back.";
    private const string PARAGRAPH_REMOVED_AFTER_ACCEPT = "The paragraph \"{0}\" was removed after these changes were accepted, so nothing was undone. Edit the other paragraphs by hand to change them back.";
    private const string REMOVED_AFTER_ACCEPT = "A paragraph was removed after these changes were accepted, so nothing was undone. Edit the other paragraphs by hand to change them back.";
    private const string ONLY_PARAGRAPH_REMOVED_AFTER_ACCEPT = "The paragraph \"{0}\" was removed after this change was accepted, so it cannot be undone. Ask Inia to write the paragraph again if you need it.";
    private const string ONLY_REMOVED_AFTER_ACCEPT = "The paragraph was removed after this change was accepted, so it cannot be undone. Ask Inia to write the paragraph again if you need it.";
    private const string PARAGRAPH_REMOVED = "The paragraph \"{0}\" was removed since this was proposed, so nothing was accepted. Discard these changes, or ask Inia to propose them again.";
    private const string PARAGRAPH_CHANGED_AFTER_ACCEPT = "The paragraph \"{0}\" changed after these changes were accepted, so nothing was undone. Edit it by hand to change it back.";
    private const string PARAGRAPH_CHANGED = "The paragraph \"{0}\" changed since this was proposed, so nothing was accepted. Ask Inia to propose the change again.";

    /// <summary>The message of a 409 on Accept when the report or the set moved since the analyst saw it.</summary>
    public const string CHANGED_SINCE_PROPOSED = "The report changed since this was proposed, so nothing was accepted. Ask Inia to propose the change again.";

    public static Error InputInvalid(string field, string problem) => Tool(
        INPUT_INVALID, $"{field} {problem}. Send it as the tool's input schema describes.");

    public static Error TurnClosed => Tool(
        TURN_CLOSED, "this request has ended, so no proposal can join it. Stop and answer the analyst.");

    public static Error ParagraphNotFound(string paragraphId) => Tool(
        PARAGRAPH_NOT_FOUND, $"no paragraph of kind Paragraph has id {paragraphId} in this report. Take the id of a Paragraph from report.json and call again.");

    public static Error BaseChanged => Tool(
        BASE_CHANGED, "the paragraph changed after report.json was staged, or baseSha256 is not its sha256 there. Tell the analyst the paragraph changed, and propose nothing more for it in this request.");

    public static Error NoChange => Tool(
        NO_CHANGE, "newText is the paragraph's current text. Change the text, or leave the paragraph as it is.");

    public static Error ExplanationMissing => Tool(
        EXPLANATION_MISSING, "explanation is empty. Say in one or two sentences what you changed and why, and call again.");

    public static Error ExplanationTooLong => Tool(
        EXPLANATION_TOO_LONG, $"explanation is longer than {ReportAgentTools.EXPLANATION_MAX_LENGTH} characters. Shorten it to one or two sentences and call again.");

    public static Error CitationNotFound(string factId) => Tool(
        CITATION_NOT_FOUND, $"newText has a <fact id=\"{factId}\"> marker that is not one of this paragraph's citations. Keep only the paragraph's own markers, give a new figure's source in sources, and call again.");

    public static Error SourceNotInText(int index) => Tool(
        SOURCE_NOT_IN_TEXT, string.Format(CultureInfo.InvariantCulture, "sources item {0} names a figure that newText does not contain. Write the figure exactly as newText writes it, and call again.", index + 1));

    public static Error SourceNotFound(int index) => Tool(
        SOURCE_NOT_FOUND, string.Format(CultureInfo.InvariantCulture, "sources item {0} names a document or page that is not one of this report's. Take the name and page from the documents list and call again.", index + 1));

    public static Error MarkerNotExact => Tool(
        MARKER_NOT_EXACT, "newText has a fact marker not written exactly as <fact id=\"...\">. Write each marker in lower case, with the id in double quotes and nothing else in the tag, and call again.");

    public static Error Busy => Tool(
        BUSY, "other proposals of this request were being recorded at the same moment, so this one was not. Call again with the same arguments.");

    public static Error SetClosed => Tool(
        SET_CLOSED, "the draft this request adds to is no longer open: the analyst accepted, discarded or changed it. Tell the analyst, and propose nothing more in this request.");

    public static Error Html(IReadOnlyList<ReportHtmlProblem> problems)
    {
        ReportHtmlProblem first = problems[0];
        string more = problems.Count > 1
            ? string.Format(CultureInfo.InvariantCulture, " {0} more problems follow it.", problems.Count - 1)
            : string.Empty;
        return Error.Validation(first.Kind, first.Message + more);
    }

    public static Error SetNotFound => Error.NotFound(
        SET_NOT_FOUND_CODE, "These proposed changes were not found in this report. Open the report again to see Inia's latest changes.");

    public static Error SetChanged => Error.Conflict(SET_CHANGED_CODE, CHANGED_SINCE_PROPOSED);

    public static Error ParagraphChanged(string? name) => Error.Conflict(
        SET_CHANGED_CODE,
        string.IsNullOrWhiteSpace(name) ? CHANGED_SINCE_PROPOSED : string.Format(CultureInfo.InvariantCulture, PARAGRAPH_CHANGED, name));

    public static Error SetRevised => Error.Conflict(
        SET_REVISED_CODE, "Inia added to these changes after you opened them, so nothing was accepted. Open the conversation again, review the changes, then accept.");

    public static Error SetIncomplete => Error.Conflict(
        SET_INCOMPLETE_CODE, "Inia stopped before it finished these changes, so they cannot be accepted. Discard them, or ask Inia again.");

    public static Error SetHasWorkbook => Error.Conflict(
        SET_HAS_WORKBOOK_CODE, "These changes include a workbook, which cannot be accepted yet, so nothing was accepted. Discard them, or ask Inia to change only the text.");

    /// <summary>Not a refusal: the set was accepted at the version the analyst names, so Accept succeeds and writes nothing.</summary>
    public static Error AlreadyAccepted => Error.Conflict(ALREADY_ACCEPTED_CODE, "These changes were already accepted.");

    public static Error SetDiscarded => Error.Conflict(
        SET_DISCARDED_CODE, "These proposed changes were discarded, so they cannot be accepted. Ask Inia to propose the change again.");

    public static Error SetAccepted => Error.Conflict(
        SET_ACCEPTED_CODE, "These proposed changes were already accepted, so they cannot be discarded. Edit the paragraph by hand to change it again.");

    public static Error SetInProgress => Error.Conflict(
        SET_IN_PROGRESS_CODE, "Inia is still working on these changes. Accept or discard them when Inia has answered.");

    public static Error SetNotAccepted => Error.Conflict(
        SET_NOT_ACCEPTED_CODE, "These changes were not accepted, so there is nothing to undo.");

    public static Error ChangedAfterAccept(string? name) => Error.Conflict(
        CHANGED_AFTER_ACCEPT_CODE,
        string.IsNullOrWhiteSpace(name) ? CHANGED_AFTER_ACCEPT : string.Format(CultureInfo.InvariantCulture, PARAGRAPH_CHANGED_AFTER_ACCEPT, name));

    public static Error RemovedAfterAccept(string? name, bool onlyParagraph)
    {
        bool named = !string.IsNullOrWhiteSpace(name);
        string message = (onlyParagraph, named) switch
        {
            (true, true) => string.Format(CultureInfo.InvariantCulture, ONLY_PARAGRAPH_REMOVED_AFTER_ACCEPT, name),
            (true, false) => ONLY_REMOVED_AFTER_ACCEPT,
            (false, true) => string.Format(CultureInfo.InvariantCulture, PARAGRAPH_REMOVED_AFTER_ACCEPT, name),
            _ => REMOVED_AFTER_ACCEPT,
        };
        return Error.Conflict(CHANGED_AFTER_ACCEPT_CODE, message);
    }

    public static Error ParagraphRemoved(string name) => Error.Conflict(
        SET_CHANGED_CODE, string.Format(CultureInfo.InvariantCulture, PARAGRAPH_REMOVED, name));

    public static Error SetNeedsConfirmation => Error.Validation(
        SET_NEEDS_CONFIRMATION_CODE, "These changes carry a warning at the top. Read it, then accept again and confirm.");

    private static Error Tool(string code, string problemAndNextStep)
    {
        return Error.Validation(code, $"{code}: {problemAndNextStep}");
    }
}
