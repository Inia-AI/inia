using System.Globalization;
using System.Text;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The note a report turn sends Inia after the analyst's words when something changed since Inia's
/// last answer in the conversation: each of the conversation's sets accepted, discarded, undone or
/// gone stale since then, each paragraph whose text changed outside those sets, and the draft as it
/// stands now. It also names, before every message until they are proposed again, the changes of the
/// draft that an unfinished message wrote, because they keep the analyst from accepting it. Inia's memory is the conversation, and these happen between messages, so without the
/// note Inia answers as if its earlier proposals still stood. The note states facts and never names
/// who wrote a paragraph. It goes only to the runtime: the turn keeps the analyst's message as typed.
/// </summary>
public sealed class ReportSinceLastAnswer
{
    public const string OPEN_TAG = "<since_last_answer>";
    public const string CLOSE_TAG = "</since_last_answer>";

    private const string HEADER = "Since you read the files for your last answer ({0:yyyy-MM-dd HH:mm} UTC):";
    private const string ACCEPTED = "- The analyst accepted your draft ({0}).";
    private const string DISCARDED = "- The analyst discarded your draft ({0}).";
    private const string UNDONE = "- The analyst undid your accepted changes ({0}).";
    private const string ACCEPTED_THEN_UNDONE = "- The analyst accepted your draft, then undid it ({0}).";
    private const string STALE = "- Your draft went stale, because the report's text changed after you proposed it ({0}).";
    private const string TEXT_CHANGED = "- The text of {0} changed outside your proposals.";
    private const string REMOVED = "- {0} was removed from the report.";
    private const string MORE_CHANGED = "- The text of {0} more paragraphs changed outside your proposals.";
    private const string BLOCKED = "- The analyst cannot accept your draft, because the message that last proposed these changes did not finish ({0}). Propose each of them again, even when its text stays the same.";
    private const string WORKBOOK_NAME = "the workbook {0}";
    private const string DRAFT_NOW = "Now: your draft holds {0}: {1}.";
    private const string NO_DRAFT_NOW = "Now: no draft is open.";
    private const string DETAIL = "draft.md and report.json hold the detail.";
    private const string PLACE_NAME = "{0} / {1}";
    private const string NAME_SEPARATOR = "; ";
    private const string UNNAMED = "(no title)";
    private const int MAX_PARAGRAPH_LINES = 10;

    private readonly IUserDataUnitOfWork _userData;

    public ReportSinceLastAnswer(IUserDataUnitOfWork userData)
    {
        _userData = userData;
    }

    /// <summary>
    /// The note for message <paramref name="turnNumber"/> of the conversation, wrapped in
    /// <see cref="OPEN_TAG"/> and <see cref="CLOSE_TAG"/>; null when no change of the draft is blocked
    /// and either no earlier message has an answer or nothing changed since Inia read the files for it. Inia's last answer is the newest earlier
    /// turn that completed. The note counts from when that turn started, just after its files were
    /// staged, so a Discard or hand edit made while it ran is not lost; a turn with no start time
    /// counts from when it completed. Inia's own work in a turn writes no revision and leaves its set
    /// open, so the note never reports it.
    /// </summary>
    public async Task<string?> NoteAsync(
        string organizationId,
        string executionId,
        string conversationId,
        int turnNumber,
        CancellationToken cancellationToken)
    {
        DateTime? since = await _userData.Repository<AgentConversationTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(turn => turn.ConversationId == conversationId
                && turn.Number < turnNumber
                && turn.Status == AgentConversationTurnStatus.Completed
                && turn.CompletedAt != null)
            .OrderByDescending(static turn => turn.Number)
            .Select(static turn => turn.StartedAt ?? turn.CompletedAt)
            .FirstOrDefaultAsync(cancellationToken);
        IQueryable<ReportProposalSet> conversationSets = _userData.Repository<ReportProposalSet>()
            .GetAll()
            .AsNoTracking()
            .Where(set => set.OrganizationId == organizationId
                && set.WorkflowExecutionId == executionId
                && set.ConversationId == conversationId);
        ReportProposalSet? draft = await conversationSets
            .Include(static set => set.Items)
            .Where(static set => set.State == ReportProposalSetState.Open)
            .OrderByDescending(static set => set.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (draft is not null && !draft.Changes.Any())
        {
            draft = null;
        }

        List<ReportProposalItem> blocked = await BlockedAsync(draft, cancellationToken);
        List<ReportProposalSet> decided = [];
        Dictionary<string, bool> removedById = [];
        if (since is DateTime readAt)
        {
            decided = await DecidedAsync(conversationSets, readAt, cancellationToken);
            removedById = await WrittenAsync(organizationId, executionId, conversationSets, readAt, cancellationToken);
        }

        if (decided.Count == 0 && removedById.Count == 0 && blocked.Count == 0)
        {
            return null;
        }

        List<ReportProposalSet> listed = draft is null ? decided : [.. decided, draft];
        IEnumerable<string> named = listed
            .SelectMany(static set => set.Changes)
            .Select(static item => item.TargetId)
            .Concat(removedById.Keys);
        Dictionary<string, ProposalPlace> places = await ReportProposalSetViews.PlacesAsync(_userData, organizationId, executionId, named, cancellationToken);

        var text = new StringBuilder(OPEN_TAG).Append('\n');
        if (since is DateTime lastRead)
        {
            _ = text.AppendFormat(CultureInfo.InvariantCulture, HEADER, lastRead).Append('\n');
            foreach (ReportProposalSet set in decided)
            {
                _ = text.AppendFormat(CultureInfo.InvariantCulture, SetLine(set, lastRead), Names(set.Changes, places)).Append('\n');
            }
        }

        List<string> paragraphs = [.. removedById.Keys.OrderBy(id => Order(id, places)).ThenBy(static id => id, StringComparer.Ordinal)];
        foreach (string id in paragraphs.Take(MAX_PARAGRAPH_LINES))
        {
            _ = text.AppendFormat(CultureInfo.InvariantCulture, removedById[id] ? REMOVED : TEXT_CHANGED, Name(id, places)).Append('\n');
        }

        if (paragraphs.Count > MAX_PARAGRAPH_LINES)
        {
            _ = text.AppendFormat(CultureInfo.InvariantCulture, MORE_CHANGED, paragraphs.Count - MAX_PARAGRAPH_LINES).Append('\n');
        }

        if (blocked.Count > 0)
        {
            _ = text.AppendFormat(CultureInfo.InvariantCulture, BLOCKED, Names(blocked, places)).Append('\n');
        }

        if (draft is null)
        {
            _ = text.Append(NO_DRAFT_NOW);
        }
        else
        {
            _ = text.AppendFormat(CultureInfo.InvariantCulture, DRAFT_NOW, ReportProposalSetViews.Summary(draft.Items), Names(draft.Changes, places));
        }

        return text.Append('\n').Append(DETAIL).Append('\n').Append(CLOSE_TAG).ToString();
    }

    /// <summary>The conversation's sets accepted, discarded, undone or gone stale after <paramref name="readAt"/>, oldest first.</summary>
    private static Task<List<ReportProposalSet>> DecidedAsync(IQueryable<ReportProposalSet> conversationSets, DateTime readAt, CancellationToken cancellationToken)
    {
        return conversationSets
            .Include(static set => set.Items)
            .Where(set => set.State != ReportProposalSetState.Open && set.UpdatedAt > readAt)
            .OrderBy(static set => set.UpdatedAt)
            .ToListAsync(cancellationToken);
    }

    /// <summary>The paragraphs whose text changed after <paramref name="readAt"/> outside the conversation's sets, each with whether it was removed.</summary>
    private async Task<Dictionary<string, bool>> WrittenAsync(
        string organizationId,
        string executionId,
        IQueryable<ReportProposalSet> conversationSets,
        DateTime readAt,
        CancellationToken cancellationToken)
    {
        List<ParagraphWrite> writes = await _userData.Repository<ReportParagraphRevision>()
            .GetAll()
            .AsNoTracking()
            .Where(revision => revision.OrganizationId == organizationId
                && revision.WorkflowExecutionId == executionId
                && revision.CreatedAt > readAt
                && (revision.ProposalSetId == null || !conversationSets.Any(set => set.Id == revision.ProposalSetId))
                && (revision.Origin == ReportParagraphRevisionOrigin.Delete || revision.OldContent != revision.NewContent))
            .OrderBy(static revision => revision.CreatedAt)
            .Select(static revision => new ParagraphWrite(revision.ReportParagraphId, revision.Origin == ReportParagraphRevisionOrigin.Delete))
            .ToListAsync(cancellationToken);
        return writes
            .GroupBy(static write => write.ParagraphId, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.Last().Removed, StringComparer.Ordinal);
    }

    /// <summary>The changes of <paramref name="draft"/> that an unfinished message wrote, which keep the analyst from accepting it.</summary>
    private async Task<List<ReportProposalItem>> BlockedAsync(ReportProposalSet? draft, CancellationToken cancellationToken)
    {
        if (draft is null)
        {
            return [];
        }

        HashSet<string> unfinished = await ReportProposalSetViews.UnfinishedTurnIdsAsync(_userData, [draft], cancellationToken);
        return [.. draft.Changes.Where(item => unfinished.Contains(ReportProposalSetViews.WriterOf(item, draft)))];
    }

    /// <summary>The line of a set by where it stands now; an Undo of a set accepted inside the window says both.</summary>
    private static string SetLine(ReportProposalSet set, DateTime readAt)
    {
        return set.State switch
        {
            ReportProposalSetState.Accepted => ACCEPTED,
            ReportProposalSetState.Discarded => DISCARDED,
            ReportProposalSetState.Restored when set.DecidedAt > readAt => ACCEPTED_THEN_UNDONE,
            ReportProposalSetState.Restored => UNDONE,
            _ => STALE,
        };
    }

    /// <summary>What <paramref name="changes"/> change: the paragraphs in report order, as draft.md names them, then the workbooks.</summary>
    private static string Names(IEnumerable<ReportProposalItem> changes, Dictionary<string, ProposalPlace> places)
    {
        return string.Join(NAME_SEPARATOR, changes
            .OrderBy(static item => item.Kind)
            .ThenBy(item => Order(item.TargetId, places))
            .ThenBy(static item => item.TargetId, StringComparer.Ordinal)
            .Select(item => item.Kind == ReportProposalItemKind.Workbook ? WorkbookName(item) : Name(item.TargetId, places)));
    }

    private static string WorkbookName(ReportProposalItem item)
    {
        string? name = ReportWorkbookProposal.FromJson(item.NewContent)?.WorkbookName;
        return string.Format(CultureInfo.InvariantCulture, WORKBOOK_NAME, string.IsNullOrWhiteSpace(name) ? UNNAMED : ReportPromptText.OneLine(name));
    }

    /// <summary>The paragraph's section and subheading, as text that adds no line or tag to the note.</summary>
    private static string Name(string id, Dictionary<string, ProposalPlace> places)
    {
        ProposalPlace? place = places.GetValueOrDefault(id);
        return string.Format(
            CultureInfo.InvariantCulture,
            PLACE_NAME,
            string.IsNullOrWhiteSpace(place?.Section) ? UNNAMED : ReportPromptText.OneLine(place.Section),
            string.IsNullOrWhiteSpace(place?.Subheading) ? UNNAMED : ReportPromptText.OneLine(place.Subheading));
    }

    private static (int Section, int Paragraph) Order(string id, Dictionary<string, ProposalPlace> places)
    {
        return places.TryGetValue(id, out ProposalPlace? place) ? (place.SectionOrder, place.Order) : (int.MaxValue, int.MaxValue);
    }

    /// <param name="Removed">Whether the write deleted the paragraph.</param>
    private sealed record ParagraphWrite(string ParagraphId, bool Removed);
}
