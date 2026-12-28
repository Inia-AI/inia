using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Puts a draft back when a message did not finish what it was doing to it.
/// <para>
/// A message that ended with no answer, because it was stopped, failed or was declined, gives back
/// the workbook items it replaced, each with its checked file
/// (<see cref="ReportWorkbookProposal.Earlier"/>), and the paragraphs it took out of the draft
/// (<see cref="ReportRemovedParagraph"/>). A paragraph the message changed stays as the message left
/// it, and keeps the draft from being accepted until it is proposed again. An item whose new file
/// passed its check keeps nothing to put back.
/// </para>
/// <para>
/// A message that answered, and whose later round then failed or was stopped, keeps the answer of
/// the last round the platform checked, so the draft goes back to what that check saw
/// (<see cref="ReturnToCheckedAsync"/>). That state is stored with the draft
/// (<see cref="ReportCheckedDraft"/>), so a host that dies loses nothing: the draft stays blocked
/// however the message settles, and the next message puts it back.
/// </para>
/// </summary>
public sealed class ReportDraftRestore
{
    private const int ATTEMPTS = 3;

    private readonly IUserDataUnitOfWork _userData;
    private readonly ReportPendingWorkbooks _pending;
    private readonly ILogger<ReportDraftRestore> _logger;

    public ReportDraftRestore(IUserDataUnitOfWork userData, ReportPendingWorkbooks pending, ILogger<ReportDraftRestore> logger)
    {
        _userData = userData;
        _pending = pending;
        _logger = logger;
    }

    /// <summary>Puts back what unfinished turn <paramref name="turnId"/> replaced or took out in an open set. Safe to repeat.</summary>
    public Task RestoreAsync(string turnId, CancellationToken cancellationToken)
    {
        return RetryAsync(() => RestoreOnceAsync(turnId, cancellationToken));
    }

    /// <summary>
    /// Settles what the conversation's earlier messages left undone in its open sets, for one whose
    /// undo was lost because the host stopped. The newest message goes first, since undoing it can
    /// bring back a change of an older one, whose stored state must still be there to block it.
    /// Called before a message can change the draft, so nothing newer is undone; a save that fails
    /// therefore fails the message.
    /// </summary>
    public async Task RestoreUnfinishedAsync(string conversationId, CancellationToken cancellationToken)
    {
        List<ReportProposalSet> open = await _userData.Repository<ReportProposalSet>()
            .GetAll()
            .AsNoTracking()
            .Include(static set => set.Items)
            .Where(set => set.ConversationId == conversationId && set.State == ReportProposalSetState.Open)
            .ToListAsync(cancellationToken);
        List<string> answered = await _userData.Repository<ReportProposalItem>()
            .GetAll()
            .Where(item => item.Kind == ReportProposalItemKind.CheckedDraft
                && item.Set!.ConversationId == conversationId
                && _userData.Repository<AgentConversationTurn>().GetAll().Any(turn => turn.Id == item.TargetId && turn.Status == AgentConversationTurnStatus.Completed))
            .Select(static item => item.TargetId)
            .Distinct()
            .ToListAsync(cancellationToken);
        List<string> undone = [.. answered.Union(await ReportProposalSetViews.UnfinishedTurnIdsAsync(_userData, open, cancellationToken), StringComparer.Ordinal)];
        List<string> newestFirst = await _userData.Repository<AgentConversationTurn>()
            .GetAll()
            .Where(turn => undone.Contains(turn.Id))
            .OrderByDescending(static turn => turn.Number)
            .Select(static turn => turn.Id)
            .ToListAsync(cancellationToken);
        foreach (string turnId in newestFirst)
        {
            if (answered.Contains(turnId))
            {
                await RetryAsync(() => ReturnToCheckedOnceAsync(turnId, settled: true, cancellationToken));
            }
            else
            {
                await RestoreAsync(turnId, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Makes the open draft of turn <paramref name="turnId"/> what the platform's last finished check
    /// saw: its items, its warning and its sentence. The draft gets a new version only when something
    /// differed. An open set the turn opened after that check is removed. The stored state stays: the
    /// turn is in flight, and a late call of the lost round may still write. Does nothing when no
    /// check is stored. When a workbook file that check passed is gone, or a later message changed the
    /// draft, only the paragraphs the turn took out go back, and its other changes stay blocked until
    /// they are proposed again. Safe to repeat.
    /// </summary>
    public Task ReturnToCheckedAsync(string turnId, CancellationToken cancellationToken)
    {
        return RetryAsync(() => ReturnToCheckedOnceAsync(turnId, settled: false, cancellationToken));
    }

    private async Task RetryAsync(Func<Task> restore)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await restore();
                return;
            }
            catch (DbUpdateException) when (attempt < ATTEMPTS)
            {
                _userData.ClearChangeTracker();
            }
        }
    }

    private async Task RestoreOnceAsync(string turnId, CancellationToken cancellationToken)
    {
        List<ReportProposalItem> items = await _userData.Repository<ReportProposalItem>()
            .GetAll()
            .Include(static item => item.Set!.Items)
            .Where(item => item.TurnId == turnId
                && (item.Kind == ReportProposalItemKind.Workbook || item.Kind == ReportProposalItemKind.RemovedParagraph)
                && item.Set!.State == ReportProposalSetState.Open)
            .ToListAsync(cancellationToken);
        var dropped = new List<string>();
        var restored = new List<ReportProposalSet>();
        foreach (ReportProposalItem item in items)
        {
            ReportProposalSet set = item.Set!;
            bool back = item.Kind == ReportProposalItemKind.Workbook ? PutBackWorkbook(item, set, turnId, dropped) : PutBackParagraph(item, set);
            if (back)
            {
                set.Version = ReportProposalSet.NewVersion();
                set.UpdatedAt = DateTime.UtcNow;
                restored.Add(set);
            }
        }

        if (restored.Count == 0)
        {
            return;
        }

        _ = await _userData.CompleteAsync(cancellationToken);
        _logger.LogInformation("Report turn {TurnId} ended unfinished: {Count} change(s) of set {SetId} went back to what they were", turnId, restored.Count, restored[0].Id);
        await _pending.DeleteAsync(restored[0].OrganizationId, dropped);
    }

    private static bool PutBackWorkbook(ReportProposalItem item, ReportProposalSet set, string turnId, List<string> dropped)
    {
        if (ReportWorkbookProposal.FromJson(item.NewContent)?.Earlier is not { } earlier || earlier.ReplacedByTurnId != turnId)
        {
            return false;
        }

        string content = earlier.Proposal.ToJson();
        dropped.AddRange(ReportPendingWorkbooks.DocumentIdsDropped(item.NewContent, content));
        item.NewContent = content;
        item.Explanation = earlier.Explanation;
        item.ArgumentsSha256 = earlier.ArgumentsSha256;
        item.TurnId = earlier.TurnId;
        set.HeadlineWarning = ReportFigureGate.HeadlineWarning(set.Items
            .Where(static other => other.Kind == ReportProposalItemKind.Workbook)
            .Select(static other => ReportWorkbookProposal.FromJson(other.NewContent))
            .Where(static proposal => proposal?.Check is { Passed: true })
            .SelectMany(static proposal => proposal!.Headline()));
        set.FigureNotice = Both(set.FigureNotice, earlier.FigureNotice);
        return true;
    }

    /// <summary>Puts the paragraph's change back in place of its marker. A marker whose paragraph is in the draft again only goes.</summary>
    private bool PutBackParagraph(ReportProposalItem marker, ReportProposalSet set)
    {
        if (set.Items.Any(item => item.Kind == ReportProposalItemKind.Paragraph && item.TargetId == marker.TargetId))
        {
            ReportProposalDrafts.Remove(_userData, set, marker);
            return true;
        }

        if (ReportRemovedParagraph.FromJson(marker.NewContent) is not { } removed)
        {
            return false;
        }

        ReportProposalItem item = ReportProposalDrafts.NewItem(_userData, set, ReportProposalItemKind.Paragraph, marker.TargetId);
        item.BaseSha256 = marker.BaseSha256;
        item.OldContent = marker.OldContent;
        item.NewContent = removed.NewContent;
        item.Explanation = removed.Explanation;
        item.SourcesJson = removed.SourcesJson;
        item.ArgumentsSha256 = removed.ArgumentsSha256;
        item.TurnId = removed.TurnId;
        set.FigureNotice = Both(set.FigureNotice, removed.FigureNotice);
        ReportProposalDrafts.Remove(_userData, set, marker);
        return true;
    }

    private async Task ReturnToCheckedOnceAsync(string turnId, bool settled, CancellationToken cancellationToken)
    {
        _userData.ClearChangeTracker();
        ReportProposalItem? stored = await _userData.Repository<ReportProposalItem>()
            .GetAll()
            .FirstOrDefaultAsync(item => item.Kind == ReportProposalItemKind.CheckedDraft && item.TargetId == turnId, cancellationToken);
        if (stored is null)
        {
            return;
        }

        List<ReportProposalSet> open = await _userData.Repository<ReportProposalSet>()
            .GetAll()
            .Include(static set => set.Items)
            .Where(set => (set.Id == stored.SetId || set.TurnId == turnId) && set.State == ReportProposalSetState.Open)
            .ToListAsync(cancellationToken);
        if (ReportCheckedDraft.FromJson(stored.NewContent) is not { } reviewed
            || !await HasItsFilesAsync(reviewed, cancellationToken)
            || await ChangedLaterAsync(turnId, open, cancellationToken))
        {
            await KeepLaterChangesAsync(stored, open, settled, cancellationToken);
            return;
        }

        var dropped = new List<string>();
        int changed = 0;
        foreach (ReportProposalSet set in open)
        {
            List<string> before = PendingIn(set);
            if (set.Id == stored.SetId)
            {
                if (ReturnTo(set, reviewed))
                {
                    changed++;
                }

                dropped.AddRange(before.Except(PendingIn(set), StringComparer.Ordinal));
            }
            else
            {
                _userData.Repository<ReportProposalSet>().Remove(set);
                dropped.AddRange(before);
                changed++;
            }
        }

        if (settled)
        {
            _userData.Repository<ReportProposalItem>().Remove(stored);
        }

        _ = await _userData.CompleteAsync(cancellationToken);
        if (changed > 0)
        {
            _logger.LogInformation("Report turn {TurnId} lost a later round: set {SetId} went back to what its last check saw", turnId, stored.SetId);
            await _pending.DeleteAsync(open[0].OrganizationId, dropped);
        }
    }

    /// <summary>
    /// Whether a message after <paramref name="turnId"/> wrote in <paramref name="open"/>. The
    /// platform puts a draft back before the next message starts, so that takes a release that does
    /// not know the stored state, or one that could not be put back.
    /// </summary>
    private async Task<bool> ChangedLaterAsync(string turnId, List<ReportProposalSet> open, CancellationToken cancellationToken)
    {
        List<string> writing = [.. open.SelectMany(ReportProposalSetViews.WritingTurnIds).Distinct(StringComparer.Ordinal)];
        IQueryable<AgentConversationTurn> turns = _userData.Repository<AgentConversationTurn>().GetAll();
        return await turns.AnyAsync(
            turn => writing.Contains(turn.Id) && turns.Any(lost => lost.Id == turnId && lost.ConversationId == turn.ConversationId && lost.Number < turn.Number),
            cancellationToken);
    }

    /// <summary>
    /// For a checked state that cannot be put back: gives back the paragraphs that its turn took out
    /// after the check, since a marker is no change Inia can propose again. The stored state goes once
    /// the turn left nothing unchecked.
    /// </summary>
    private async Task KeepLaterChangesAsync(ReportProposalItem stored, List<ReportProposalSet> open, bool settled, CancellationToken cancellationToken)
    {
        foreach (ReportProposalSet set in open)
        {
            int back = ReportCheckedDraft.Unchecked(stored, set)
                .Where(static item => item.Kind == ReportProposalItemKind.RemovedParagraph)
                .Count(marker => PutBackParagraph(marker, set));
            if (back > 0)
            {
                set.Version = ReportProposalSet.NewVersion();
                set.UpdatedAt = DateTime.UtcNow;
            }
        }

        int left = open.Sum(set => ReportCheckedDraft.Unchecked(stored, set).Count);
        if (settled && left == 0)
        {
            _userData.Repository<ReportProposalItem>().Remove(stored);
        }

        _ = await _userData.CompleteAsync(cancellationToken);
        _logger.LogWarning("The checked state of report turn {TurnId} cannot be put back; {Count} change(s) it left unchecked block the draft", stored.TargetId, left);
    }

    /// <summary>Whether every workbook file of the checked state is still stored: a later check that passed may have deleted one.</summary>
    private async Task<bool> HasItsFilesAsync(ReportCheckedDraft reviewed, CancellationToken cancellationToken)
    {
        List<string> ids = ReportPendingWorkbooks.DocumentIdsIn(
            reviewed.Items.Where(static item => item.Kind == ReportProposalItemKind.Workbook).Select(static item => item.NewContent));
        return ids.Count == 0 || await _userData.Repository<Document>().GetAll().CountAsync(document => ids.Contains(document.Id), cancellationToken) == ids.Distinct(StringComparer.Ordinal).Count();
    }

    /// <summary>Copies <paramref name="reviewed"/> onto the tracked set; true when something differed.</summary>
    private bool ReturnTo(ReportProposalSet set, ReportCheckedDraft reviewed)
    {
        bool changed = !string.Equals(set.FigureNotice, reviewed.FigureNotice, StringComparison.Ordinal)
            || !string.Equals(set.HeadlineWarning, reviewed.HeadlineWarning, StringComparison.Ordinal);
        foreach (ReportProposalItem item in set.Items.Where(item => item.Kind != ReportProposalItemKind.CheckedDraft && !reviewed.Items.Any(kept => IsSame(kept, item))).ToList())
        {
            ReportProposalDrafts.Remove(_userData, set, item);
            changed = true;
        }

        foreach (ReportCheckedItem was in reviewed.Items)
        {
            ReportProposalItem? item = set.Items.FirstOrDefault(item => IsSame(was, item));
            if (item is not null && ReportCheckedItem.Of(item) == was)
            {
                continue;
            }

            item ??= ReportProposalDrafts.NewItem(_userData, set, was.Kind, was.TargetId);
            item.BaseSha256 = was.BaseSha256;
            item.OldContent = was.OldContent;
            item.NewContent = was.NewContent;
            item.Explanation = was.Explanation;
            item.SourcesJson = was.SourcesJson;
            item.ArgumentsSha256 = was.ArgumentsSha256;
            item.TurnId = was.TurnId;
            changed = true;
        }

        if (changed)
        {
            set.FigureNotice = reviewed.FigureNotice;
            set.HeadlineWarning = reviewed.HeadlineWarning;
            set.Version = ReportProposalSet.NewVersion();
            set.UpdatedAt = DateTime.UtcNow;
        }

        return changed;
    }

    private static bool IsSame(ReportCheckedItem one, ReportProposalItem other)
    {
        return one.Kind == other.Kind && one.TargetId == other.TargetId;
    }

    private static List<string> PendingIn(ReportProposalSet set)
    {
        return ReportPendingWorkbooks.DocumentIdsIn(set.Items.Where(static item => item.Kind == ReportProposalItemKind.Workbook).Select(static item => item.NewContent));
    }

    /// <summary>The set's sentence now and the one it had with the earlier item, since each may name a place the other does not.</summary>
    private static string? Both(string? now, string? earlier)
    {
        if (now is null || earlier is null)
        {
            return now ?? earlier;
        }

        return now.Contains(earlier, StringComparison.Ordinal) ? now : now + ReportFigureGate.HEADLINE_SEPARATOR + earlier;
    }
}
