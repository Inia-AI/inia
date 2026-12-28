using System.Text;
using System.Text.Json;
using ErrorOr;
using IniaAi.Common;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.Citations;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Specifications.WorkflowExecutions;
using IniaAi.Common.Text;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The one writer of a report paragraph: a hand edit, a paragraph or section delete, Inia's Accept
/// and its Undo, and a restore from History all write through it. Each write runs in one
/// transaction: it locks the paragraph's row by id, reads the row again, and refuses when the
/// paragraph is gone or, for a write that names a base, when the content read no longer hashes to
/// it. It then cleans new text by <see cref="ReportHtml.Clean"/>, drops a numerical citation whose
/// marker left the text and records it on the revision, so an Undo or restore that brings the
/// marker back brings the citation back, and appends a <see cref="ReportParagraphRevision"/> built
/// from the row it read. A write that changes
/// a paragraph's content or removes it marks every open <see cref="ReportProposalSet"/> that changes
/// the paragraph stale, in the same transaction.
/// </summary>
public sealed class ReportParagraphWriter
{
    public const string CHANGED_CODE = "ReportParagraph.Changed";
    public const string REMOVED_CODE = "ReportParagraph.Removed";
    public const string TOO_LONG_CODE = "ReportParagraph.TooLong";
    public const string TOO_DEEP_CODE = "ReportParagraph.TooDeep";
    public const string VERSION_NOT_FOUND_CODE = "ReportParagraph.VersionNotFound";

    private const string PLACE_SEPARATOR = " · ";

    /// <summary>The key of the paragraph's current base in a refusal's metadata, so a client can take it.</summary>
    public const string BASE_METADATA_KEY = "baseSha256";

    private readonly IUserDataUnitOfWork _userData;
    private readonly ILogger<ReportParagraphWriter> _logger;
    private readonly ReportWorkbookVersions? _workbooks;

    /// <param name="workbooks">
    /// The writer of workbook versions, which an Accept and an Undo of a set with a workbook change
    /// write through in the same transaction; null where no workbook change can be accepted, and a
    /// set that holds one is then refused.
    /// </param>
    public ReportParagraphWriter(IUserDataUnitOfWork userData, ILogger<ReportParagraphWriter> logger, ReportWorkbookVersions? workbooks = null)
    {
        _userData = userData;
        _logger = logger;
        _workbooks = workbooks;
    }

    /// <summary>The refusal for a paragraph that is not in the report, shared with the paragraph's History.</summary>
    public static Error NotFound => Error.NotFound(
        description: "This paragraph was not found in the report. Open the report again to see its paragraphs.");

    private static Error SectionNotFound => Error.NotFound(
        description: "This section was not found in the report. Open the report again to see its sections.");

    private static Error EditChanged(string currentBase)
    {
        return Error.Conflict(
            CHANGED_CODE,
            "This paragraph changed after you opened it, so your edit was not saved. Save again to replace the newer text, or cancel to read it first.",
            new Dictionary<string, object> { [BASE_METADATA_KEY] = currentBase });
    }

    private static Error RemoveChanged => Error.Conflict(
        CHANGED_CODE,
        "This paragraph changed after you opened it, so it was not removed. Read the newer text, then remove it again if you still want to.");

    private static Error EditRemoved => Error.NotFound(
        REMOVED_CODE,
        "This paragraph was removed, so your edit was not saved. Copy your text before you close the editor.");

    private static Error AlreadyRemoved => Error.NotFound(
        REMOVED_CODE,
        "This paragraph was already removed. Open the report again to see its paragraphs.");

    private static Error RestoreChanged(string currentBase)
    {
        return Error.Conflict(
            CHANGED_CODE,
            "This paragraph changed after you opened its history, so nothing was restored. Read the newest version, then restore again if you still want to.",
            new Dictionary<string, object> { [BASE_METADATA_KEY] = currentBase });
    }

    private static Error RestoreRemoved => Error.NotFound(
        REMOVED_CODE,
        "This paragraph was removed, so nothing was restored. Open the report again to see its paragraphs.");

    private static Error VersionNotFound => Error.NotFound(
        VERSION_NOT_FOUND_CODE,
        "This version is not in the paragraph's history. Open History again to see its versions.");

    private static Error TooLong => Error.Validation(
        TOO_LONG_CODE,
        $"The text is longer than {ReportHtml.MAX_LENGTH:N0} characters, so it was not saved. Shorten it, then save again.");

    private static Error TooDeep => Error.Validation(
        TOO_DEEP_CODE,
        $"The text has tags nested more than {ReportHtml.MAX_NESTING} deep, so it was not saved. Remove some of the nesting, then save again.");

    /// <summary>The base of a paragraph: the SHA-256 of its content in UTF-8, as lowercase hex.</summary>
    public static string BaseOf(string? content)
    {
        return (content ?? string.Empty).GetSha256HashLowercase();
    }

    /// <summary>Writes the fields of <paramref name="edit"/> that are set, and records the write.</summary>
    public async Task<ErrorOr<Success>> EditAsync(ParagraphTarget target, ParagraphEdit edit, CancellationToken cancellationToken)
    {
        string?[] texts = [edit.Title, edit.Subtitle, edit.Content];
        if (texts.Any(static text => text?.Length > ReportHtml.MAX_LENGTH))
        {
            return Logged(TooLong, target);
        }

        if (texts.Any(static text => text is not null && ReportHtml.NestingDepth(text) > ReportHtml.MAX_NESTING))
        {
            return Logged(TooDeep, target);
        }

        string? title = edit.Title is null ? null : ReportHtml.Clean(edit.Title);
        string? subtitle = edit.Subtitle is null ? null : ReportHtml.Clean(edit.Subtitle);
        string? content = edit.Content is null ? null : ReportHtml.Clean(edit.Content);

        ReportParagraph? paragraph = await FindAsync(target, cancellationToken);
        if (paragraph is null)
        {
            return Logged(NotFound, target);
        }

        return Logged(await WriteAsync(paragraph, target, edit.BaseSha256, EditChanged, EditRemoved, ReportProposalStaleReason.HandEdit, _ =>
        {
            ReportParagraphRevision revision = NewRevision(paragraph, target, ReportParagraphRevisionOrigin.Hand);
            bool contentChanged = content is not null && !string.Equals(content, paragraph.Content, StringComparison.Ordinal);
            if (title is not null)
            {
                paragraph.Title = title;
            }

            if (subtitle is not null)
            {
                paragraph.Subtitle = subtitle;
            }

            if (edit.Confidence.HasValue)
            {
                paragraph.Confidence = edit.Confidence.Value;
            }

            Record(paragraph, revision, content);
            return Task.FromResult<ErrorOr<bool>>(contentChanged);
        }, cancellationToken), target);
    }

    /// <summary>Records the delete of the paragraph, then deletes it softly.</summary>
    public async Task<ErrorOr<Success>> DeleteAsync(ParagraphTarget target, string? baseSha256, CancellationToken cancellationToken)
    {
        ReportParagraph? paragraph = await FindAsync(target, cancellationToken);
        if (paragraph is null)
        {
            return Logged(NotFound, target);
        }

        return Logged(await WriteAsync(paragraph, target, baseSha256, _ => RemoveChanged, AlreadyRemoved, ReportProposalStaleReason.HandEdit, _ =>
        {
            Delete(paragraph, target);
            return Task.FromResult<ErrorOr<bool>>(true);
        }, cancellationToken), target);
    }

    /// <summary>
    /// Makes version <paramref name="version"/> of <see cref="ParagraphVersions"/> the paragraph's
    /// text, with a Restore revision that names it. The text goes back exactly as that version had
    /// it, and a citation whose marker it brings back comes back too. Every open set on the
    /// paragraph goes stale. When another place of the report still states a figure the restore
    /// replaced, the revision keeps one sentence that says so (<see cref="StaleFigures"/>). Restoring
    /// the text the paragraph already has writes nothing.
    /// </summary>
    public async Task<ErrorOr<Success>> RestoreVersionAsync(ParagraphTarget target, int version, string? baseSha256, CancellationToken cancellationToken)
    {
        ReportParagraph? paragraph = await FindAsync(target, cancellationToken);
        if (paragraph is null)
        {
            return Logged(NotFound, target);
        }

        return Logged(await WriteAsync(paragraph, target, baseSha256, RestoreChanged, RestoreRemoved, ReportProposalStaleReason.Restore, async token =>
        {
            List<ReportParagraphRevision> revisions = await ParagraphVersions.RevisionsOfAsync(_userData.Repository<ReportParagraphRevision>().GetAll(), target.OrganizationId, target.WorkflowExecutionId, paragraph.Id, token);
            if (ParagraphVersions.Of(paragraph.Content, revisions).SingleOrDefault(found => found.Number == version) is not ParagraphVersion restored)
            {
                return VersionNotFound;
            }

            if (string.Equals(restored.Content, paragraph.Content, StringComparison.Ordinal))
            {
                return false;
            }

            ReportParagraphRevision revision = NewRevision(paragraph, target, ReportParagraphRevisionOrigin.Restore);
            revision.RestoredVersion = version;
            Record(paragraph, revision, restored.Content, ParagraphVersions.DroppedCitations(revisions));
            revision.FigureNotice = await FigureNoticeAsync(
                target.OrganizationId, target.WorkflowExecutionId, [new TextChange(paragraph.Id, revision.OldContent, restored.Content)], StaleFigureCause.Restore, token);
            return true;
        }, cancellationToken), target);
    }

    /// <summary>
    /// Deletes a section softly with every paragraph in it, recording each paragraph's delete, under
    /// the same row locks as a paragraph write.
    /// </summary>
    public async Task<ErrorOr<Success>> DeleteSectionAsync(string organizationId, string workflowExecutionId, string sectionId, string userId, CancellationToken cancellationToken)
    {
        ReportSection? found = await _userData.Repository<ReportSection>()
            .GetFirstOrDefaultAsync(new ReportSectionByIdSpec(sectionId, workflowExecutionId, organizationId), cancellationToken);
        if (found is null)
        {
            _logger.LogInformation("ReportSection {SectionId} of execution {ExecutionId} not deleted: not found", LogSanitizer.ForLog(sectionId), LogSanitizer.ForLog(workflowExecutionId));
            return SectionNotFound;
        }

        return await _userData.InTransactionAsync<ErrorOr<Success>>(
            async token =>
            {
                _ = await LockAsync(_userData.Repository<ReportParagraph>().GetAll().Where(row => row.SectionId == sectionId), token);
                var deleted = new List<string>();
                foreach (ReportParagraph paragraph in found.Paragraphs.ToList())
                {
                    if (await _userData.ReloadAsync(paragraph) && !paragraph.IsDeleted)
                    {
                        Delete(paragraph, new ParagraphTarget(organizationId, workflowExecutionId, paragraph.Id, userId));
                        deleted.Add(paragraph.Id);
                    }
                }

                await MarkOpenSetsStaleAsync(organizationId, workflowExecutionId, deleted, ReportProposalStaleReason.HandEdit, exceptSetId: null, token);

                found.DeletedByUserId = userId;
                _userData.Repository<ReportSection>().Remove(found);
                _ = await _userData.CompleteAsync(token);
                return Result.Success;
            },
            static outcome => !outcome.IsError,
            cancellationToken);
    }

    /// <summary>
    /// Accepts an open set as the analyst saw it, in one transaction. It locks the set's paragraphs
    /// and then the set, in the order a hand edit takes them, reads them again, and refuses unless the
    /// set is the caller's (they sent the request that opened it; anyone else is told it does not
    /// exist), still open at <see cref="SetAcceptance.SeenVersion"/>, no message that feeds it still
    /// runs, every message that wrote one of its changes completed, a headline warning is confirmed,
    /// every paragraph still has its item's base and the item still passes
    /// <see cref="ReportHtml.Problems"/>, and every workbook change passed its check against the
    /// workbook's current version. It then writes every paragraph item with an Accept revision, makes
    /// each checked workbook the workbook's next version (<see cref="ReportWorkbookVersions.AcceptAsync"/>),
    /// marks every other open set on those paragraphs and workbooks stale, and records the decision.
    /// The Word copy of a workbook is made before the transaction and deleted when it does not
    /// commit. A set already accepted at that version is a success that writes nothing.
    /// </summary>
    public async Task<ErrorOr<Success>> AcceptSetAsync(SetAcceptance acceptance, CancellationToken cancellationToken)
    {
        SetDecision decision = acceptance.Decision;
        PreparedWorkbooks prepared = PreparedWorkbooks.None;
        if (_workbooks is not null)
        {
            ErrorOr<PreparedWorkbooks> preparing = await _workbooks.PrepareAcceptAsync(decision, cancellationToken);
            if (preparing.IsError)
            {
                return Logged(preparing.Errors, decision, "accepted");
            }

            prepared = preparing.Value;
        }

        string? movedSetId = null;
        ErrorOr<Success> result;
        try
        {
            result = await AcceptLockedSetAsync(acceptance, prepared, id => movedSetId = id, cancellationToken);
        }
        catch
        {
            await ReleaseAsync(prepared, mayHaveCommitted: true);
            throw;
        }

        await ReleaseAsync(prepared, mayHaveCommitted: !result.IsError);

        if (movedSetId is not null)
        {
            await MarkMovedStaleAsync(movedSetId, cancellationToken);
        }

        return Logged(result, decision, "accepted");
    }

    private Task ReleaseAsync(PreparedWorkbooks prepared, bool mayHaveCommitted)
    {
        return _workbooks is null || prepared.Items.Count == 0 ? Task.CompletedTask : _workbooks.ReleaseAsync(prepared, mayHaveCommitted);
    }

    private Task<ErrorOr<Success>> AcceptLockedSetAsync(SetAcceptance acceptance, PreparedWorkbooks prepared, Action<string> moved, CancellationToken cancellationToken)
    {
        SetDecision decision = acceptance.Decision;
        return _userData.InTransactionAsync<ErrorOr<Success>>(
            async token =>
            {
                if (await LockSetAsync(decision, token) is not LockedSet locked)
                {
                    return ReportProposalErrors.SetNotFound;
                }

                ReportProposalSet set = locked.Set;
                if (await RefusalAsync(set, acceptance, token) is Error refused)
                {
                    return refused.Code == ReportProposalErrors.ALREADY_ACCEPTED_CODE ? Result.Success : refused;
                }

                List<ReportProposalItem> items = [.. set.Changes.OrderBy(static item => item.TargetId, StringComparer.Ordinal)];
                List<ReportProposalItem> paragraphItems = [.. items.Where(static item => item.Kind == ReportProposalItemKind.Paragraph)];
                foreach (ReportProposalItem item in paragraphItems)
                {
                    if (!locked.Paragraphs.TryGetValue(item.TargetId, out ReportParagraph? paragraph))
                    {
                        return ReportProposalErrors.SetChanged;
                    }

                    if (IsRemoved(paragraph))
                    {
                        return ReportProposalErrors.ParagraphRemoved(PlaceName(paragraph));
                    }

                    if (!string.Equals(BaseOf(paragraph.Content), item.BaseSha256, StringComparison.Ordinal))
                    {
                        moved(set.Id);
                        return ReportProposalErrors.ParagraphChanged(PlaceName(paragraph));
                    }

                    IReadOnlyList<ReportHtmlProblem> problems = ReportHtml.Problems(item.NewContent, paragraph.Content);
                    if (problems.Count > 0)
                    {
                        return ReportProposalErrors.TextNotAllowed(PlaceName(paragraph), problems);
                    }
                }

                HashSet<string> writing = ReportProposalSetViews.WritingTurnIds(set);
                Dictionary<string, string> requests = await _userData.Repository<AgentConversationTurn>().GetAll()
                    .Where(turn => writing.Contains(turn.Id))
                    .ToDictionaryAsync(static turn => turn.Id, static turn => turn.UserMessage, StringComparer.Ordinal, token);
                if (_workbooks is not null && await _workbooks.AcceptAsync(prepared, set, acceptance, requests, token) is Error workbookRefused)
                {
                    if (workbookRefused.Code == ReportProposalErrors.SET_CHANGED_CODE)
                    {
                        moved(set.Id);
                    }

                    return workbookRefused;
                }

                string seenSha256 = SetSha256(items);
                foreach (ReportProposalItem item in paragraphItems)
                {
                    ReportParagraph paragraph = locked.Paragraphs[item.TargetId];
                    var target = new ParagraphTarget(decision.OrganizationId, decision.WorkflowExecutionId, paragraph.Id, decision.UserId);
                    ReportParagraphRevision revision = NewRevision(paragraph, target, ReportParagraphRevisionOrigin.Accept);
                    string turnId = item.TurnId ?? set.TurnId;
                    revision.ProposalSetId = set.Id;
                    revision.TurnId = turnId;
                    revision.Request = requests.GetValueOrDefault(turnId);
                    revision.Explanation = item.Explanation;
                    revision.SeenSha256 = seenSha256;
                    revision.FigureSources = FigureSources(item, turnId);
                    Record(paragraph, revision, ReportHtml.Clean(item.NewContent));
                }

                await MarkOpenSetsStaleAsync(decision.OrganizationId, decision.WorkflowExecutionId, locked.ParagraphIds, ReportProposalStaleReason.OtherSet, set.Id, token);
                set.State = ReportProposalSetState.Accepted;
                set.AcceptedVersion = acceptance.SeenVersion;
                set.Version = ReportProposalSet.NewVersion();
                set.DecidedByUserId = decision.UserId;
                set.DecidedAt = DateTime.UtcNow;
                set.UpdatedAt = set.DecidedAt;
                _ = await _userData.CompleteAsync(token);
                return Result.Success;
            },
            static outcome => !outcome.IsError,
            cancellationToken);
    }

    /// <summary>
    /// Undoes an accepted set, in one transaction: it locks the set's paragraphs and then the set, as
    /// Accept does, and refuses unless the set is the caller's and accepted, and every paragraph is
    /// still in the report with the text the Accept wrote. It then writes back each paragraph's text
    /// from before the Accept, with the citations the Accept dropped, and an Undo revision, marks
    /// every open set on those paragraphs stale, and moves the set to Restored, with one sentence
    /// when another place of the report still states a figure the Undo replaced
    /// (<see cref="StaleFigures"/>). Each workbook the Accept changed gets the version before the
    /// Accept back as its next version (<see cref="ReportWorkbookVersions.UndoAsync"/>), refused when
    /// the workbook got a newer version since. A set already restored is a success that writes nothing.
    /// </summary>
    public async Task<ErrorOr<Success>> RestoreSetAsync(SetDecision decision, CancellationToken cancellationToken)
    {
        ErrorOr<Success> result = await _userData.InTransactionAsync<ErrorOr<Success>>(
            async token =>
            {
                if (await LockSetAsync(decision, token) is not LockedSet locked)
                {
                    return ReportProposalErrors.SetNotFound;
                }

                ReportProposalSet set = locked.Set;
                if (set.State == ReportProposalSetState.Restored)
                {
                    return Result.Success;
                }

                if (set.State != ReportProposalSetState.Accepted)
                {
                    return ReportProposalErrors.SetNotAccepted;
                }

                List<ReportParagraphRevision> accepted = await _userData.Repository<ReportParagraphRevision>().GetAll()
                    .AsNoTracking()
                    .Where(revision => revision.ProposalSetId == set.Id && revision.Origin == ReportParagraphRevisionOrigin.Accept)
                    .ToListAsync(token);
                bool alone = accepted.Count == 1;
                foreach (ReportParagraphRevision revision in accepted)
                {
                    if (!locked.Paragraphs.TryGetValue(revision.ReportParagraphId, out ReportParagraph? paragraph))
                    {
                        return ReportProposalErrors.RemovedAfterAccept(revision.NewSubtitle, alone);
                    }

                    if (IsRemoved(paragraph))
                    {
                        return ReportProposalErrors.RemovedAfterAccept(PlaceName(paragraph), alone);
                    }

                    if (!string.Equals(paragraph.Content, revision.NewContent, StringComparison.Ordinal))
                    {
                        return ReportProposalErrors.ChangedAfterAccept(PlaceName(paragraph));
                    }
                }

                if (_workbooks is not null && await _workbooks.UndoAsync(set, decision, token) is Error workbookRefused)
                {
                    return workbookRefused;
                }

                foreach (ReportParagraphRevision revision in accepted)
                {
                    ReportParagraph paragraph = locked.Paragraphs[revision.ReportParagraphId];
                    var target = new ParagraphTarget(decision.OrganizationId, decision.WorkflowExecutionId, paragraph.Id, decision.UserId);
                    ReportParagraphRevision undo = NewRevision(paragraph, target, ReportParagraphRevisionOrigin.Undo);
                    undo.ProposalSetId = set.Id;
                    undo.TurnId = set.TurnId;
                    Record(paragraph, undo, revision.OldContent ?? string.Empty, revision.DroppedCitations);
                }

                await MarkOpenSetsStaleAsync(decision.OrganizationId, decision.WorkflowExecutionId, locked.ParagraphIds, ReportProposalStaleReason.Restore, set.Id, token);
                set.FigureNotice = await FigureNoticeAsync(
                    decision.OrganizationId,
                    decision.WorkflowExecutionId,
                    [.. accepted.Select(static revision => new TextChange(revision.ReportParagraphId, revision.NewContent, revision.OldContent ?? string.Empty))],
                    StaleFigureCause.Undo,
                    token);
                set.State = ReportProposalSetState.Restored;
                set.Version = ReportProposalSet.NewVersion();
                set.UpdatedAt = DateTime.UtcNow;
                _ = await _userData.CompleteAsync(token);
                return Result.Success;
            },
            static outcome => !outcome.IsError,
            cancellationToken);

        return Logged(result, decision, "restored");
    }

    /// <summary>
    /// Locks the workbooks the set changes (<see cref="ReportWorkbookVersions.LockAsync"/>), then the
    /// set's paragraphs one by one in id order, so two decisions on sets that share a paragraph or a
    /// workbook never wait on each other in a circle, and then the set, in the order a hand edit
    /// takes them, and reads both again: the set with its items, and every paragraph it changes,
    /// removed ones and those of a removed section or report included, with its section and report,
    /// so a refusal can name it. Null when the set is not this run's in the organization, or the
    /// caller did not send the request that opened it.
    /// </summary>
    private async Task<LockedSet?> LockSetAsync(SetDecision decision, CancellationToken cancellationToken)
    {
        IQueryable<ReportProposalSet> rows = _userData.Repository<ReportProposalSet>().GetAll()
            .Where(row => row.Id == decision.SetId
                && row.OrganizationId == decision.OrganizationId
                && row.WorkflowExecutionId == decision.WorkflowExecutionId);
        if (_workbooks is not null)
        {
            List<string> workbookIds = await rows
                .SelectMany(static row => row.Items)
                .Where(static item => item.Kind == ReportProposalItemKind.Workbook)
                .Select(static item => item.TargetId)
                .ToListAsync(cancellationToken);
            await _workbooks.LockAsync(decision.OrganizationId, decision.WorkflowExecutionId, workbookIds, cancellationToken);
        }

        List<string> ids = await rows
            .SelectMany(static row => row.Items)
            .Where(static item => item.Kind == ReportProposalItemKind.Paragraph)
            .Select(static item => item.TargetId)
            .OrderBy(static id => id)
            .ToListAsync(cancellationToken);
        IQueryable<ReportParagraph> paragraphRows = _userData.Repository<ReportParagraph>().GetAll()
            .Where(row => ids.Contains(row.Id)
                && row.Section.WorkflowReport.WorkflowExecutionId == decision.WorkflowExecutionId
                && row.Section.WorkflowReport.OrganizationId == decision.OrganizationId);
        foreach (string id in ids)
        {
            _ = await LockAsync(paragraphRows.Where(row => row.Id == id), cancellationToken);
        }

        _ = await rows.ExecuteUpdateAsync(set => set.SetProperty(row => row.Version, row => row.Version), cancellationToken);
        ReportProposalSet? set = await rows.Include(static row => row.Items).SingleOrDefaultAsync(cancellationToken);
        if (set is null || !await _userData.ReloadAsync(set) || !await SentByAsync(set, decision.UserId, cancellationToken))
        {
            return null;
        }

        Dictionary<string, ReportParagraph> paragraphs = await paragraphRows
            .IgnoreQueryFilters()
            .Include(static row => row.Section)
            .ThenInclude(static section => section.WorkflowReport)
            .ToDictionaryAsync(static row => row.Id, StringComparer.Ordinal, cancellationToken);
        foreach (ReportParagraph paragraph in paragraphs.Values)
        {
            _ = await _userData.ReloadAsync(paragraph);
        }

        return new LockedSet(set, ids, paragraphs);
    }

    /// <summary>
    /// The sentence for the analyst when a place of the report still states a figure that
    /// <paramref name="changes"/> replaced (<see cref="StaleFigures"/>); null when none does. It logs
    /// the run's id and the count of places, never a figure or a place's name.
    /// </summary>
    private async Task<string?> FigureNoticeAsync(
        string organizationId,
        string workflowExecutionId,
        IReadOnlyList<TextChange> changes,
        StaleFigureCause cause,
        CancellationToken cancellationToken)
    {
        List<StaleFigure> stale = await StaleFigures.FindAsync(_userData, organizationId, workflowExecutionId, changes, cancellationToken);
        if (stale.Count > 0)
        {
            _logger.LogInformation(
                "Report of execution {ExecutionId}: {Places} place(s) still state a figure the {Cause} replaced",
                LogSanitizer.ForLog(workflowExecutionId),
                stale.DistinctBy(static found => found.ParagraphId).Count(),
                cause);
        }

        return OldFigureNotice.ForUnanswered(stale, cause);
    }

    /// <summary>Whether the paragraph, its section or its report was removed, all of which a decision refuses.</summary>
    private static bool IsRemoved(ReportParagraph paragraph)
    {
        return paragraph.IsDeleted || paragraph.Section.IsDeleted || paragraph.Section.WorkflowReport.IsDeleted;
    }

    private ErrorOr<Success> Logged(ErrorOr<Success> result, SetDecision decision, string outcome)
    {
        if (result.IsError)
        {
            _logger.LogInformation(
                "ReportProposalSet {SetId} of execution {ExecutionId} not {Outcome}: {ErrorCode}",
                LogSanitizer.ForLog(decision.SetId),
                LogSanitizer.ForLog(decision.WorkflowExecutionId),
                outcome,
                result.FirstError.Code);
        }

        return result;
    }

    /// <summary>A paragraph named as the analyst sees it: "Section · Subheading", or whichever of the two it has.</summary>
    private static string PlaceName(ReportParagraph paragraph)
    {
        return string.Join(PLACE_SEPARATOR, new[] { paragraph.Section.Title, paragraph.Subtitle }.Where(static part => !string.IsNullOrWhiteSpace(part)));
    }

    /// <summary>Whether <paramref name="userId"/> sent the request that opened the set: only they may accept or discard it.</summary>
    private Task<bool> SentByAsync(ReportProposalSet set, string userId, CancellationToken cancellationToken)
    {
        return _userData.Repository<AgentConversationTurn>().GetAll()
            .AnyAsync(turn => turn.Id == set.TurnId && turn.UserId == userId, cancellationToken);
    }

    /// <summary>
    /// Why the locked set cannot be accepted as the analyst saw it, or <see cref="ReportProposalErrors.AlreadyAccepted"/>
    /// when it was accepted at that version; null when it can.
    /// </summary>
    private async Task<Error?> RefusalAsync(ReportProposalSet set, SetAcceptance acceptance, CancellationToken cancellationToken)
    {
        switch (set.State)
        {
            case ReportProposalSetState.Accepted when string.Equals(set.AcceptedVersion, acceptance.SeenVersion, StringComparison.Ordinal):
                return ReportProposalErrors.AlreadyAccepted;
            case ReportProposalSetState.Discarded:
                return ReportProposalErrors.SetDiscarded;
            case ReportProposalSetState.Open when !string.Equals(set.Version, acceptance.SeenVersion, StringComparison.Ordinal):
                return ReportProposalErrors.SetRevised;
            case ReportProposalSetState.Open:
                break;
            default:
                return ReportProposalErrors.SetChanged;
        }

        if (!set.Changes.Any())
        {
            return ReportProposalErrors.SetRevised;
        }

        if (ConfirmationRefusal(set, acceptance) is { } unconfirmed)
        {
            return unconfirmed;
        }

        if (_workbooks is null && set.Items.Any(static item => item.Kind == ReportProposalItemKind.Workbook))
        {
            return ReportProposalErrors.SetHasWorkbook;
        }

        IQueryable<string> joining = _userData.Repository<ReportAgentTurn>().GetAll()
            .Where(row => row.ProposalSetId == set.Id)
            .Select(static row => row.TurnId);
        HashSet<string> writing = ReportProposalSetViews.WritingTurnIds(set);
        var feeding = await _userData.Repository<AgentConversationTurn>().GetAll()
            .Where(turn => turn.Id == set.TurnId || joining.Contains(turn.Id) || writing.Contains(turn.Id))
            .Select(static turn => new { turn.Id, turn.Status })
            .ToListAsync(cancellationToken);
        if (feeding.Any(static turn => turn.Status.IsInFlight()))
        {
            return ReportProposalErrors.SetInProgress;
        }

        HashSet<string> unfinished = await ReportProposalSetViews.UnfinishedTurnIdsAsync(_userData, [set], cancellationToken);
        return unfinished.Count > 0 ? ReportProposalErrors.SetIncomplete : null;
    }

    /// <summary>
    /// Refuses an Accept that did not confirm the set's headline warning: a moved outcome cell, a
    /// moved cell nothing changed feeds, or a workbook the final recalculation could not
    /// recalculate. Read before any other rule of the set's content, so the analyst confirms what
    /// the warning says first.
    /// </summary>
    private static Error? ConfirmationRefusal(ReportProposalSet set, SetAcceptance acceptance)
    {
        return set.HeadlineWarning is not null && !acceptance.Confirmed ? ReportProposalErrors.SetNeedsConfirmation : null;
    }

    /// <summary>The SHA-256, in lowercase hex, of a set's items as the analyst sees them: target, base, new text and explanation.</summary>
    public static string SetSha256(IEnumerable<ReportProposalItem> items)
    {
        var seen = new StringBuilder();
        foreach (ReportProposalItem item in items.OrderBy(static item => item.TargetId, StringComparer.Ordinal))
        {
            _ = seen.Append(item.Kind).Append('\n')
                .Append(item.TargetId).Append('\n')
                .Append(item.BaseSha256).Append('\n')
                .Append(item.NewContent.Length).Append('\n').Append(item.NewContent)
                .Append(item.Explanation.Length).Append('\n').Append(item.Explanation);
        }

        return seen.ToString().GetSha256HashLowercase();
    }

    private void Delete(ReportParagraph paragraph, ParagraphTarget target)
    {
        _userData.Repository<ReportParagraphRevision>().Add(NewRevision(paragraph, target, ReportParagraphRevisionOrigin.Delete));
        paragraph.DeletedByUserId = target.UserId;
        _userData.Repository<ReportParagraph>().Remove(paragraph);
    }

    /// <summary>The paragraph, removed ones included, so a write to a removed paragraph can say so.</summary>
    private Task<ReportParagraph?> FindAsync(ParagraphTarget target, CancellationToken cancellationToken)
    {
        return _userData.Repository<ReportParagraph>().GetFirstOrDefaultAsync(
            new ReportParagraphIncludingRemovedSpec(target.ParagraphId, target.WorkflowExecutionId, target.OrganizationId),
            cancellationToken);
    }

    private ErrorOr<Success> Logged(ErrorOr<Success> result, ParagraphTarget target)
    {
        if (result.IsError)
        {
            LogLevel level = result.FirstError.Type is ErrorType.Conflict or ErrorType.NotFound ? LogLevel.Information : LogLevel.Warning;
            _logger.Log(
                level,
                "ReportParagraph {ParagraphId} of execution {ExecutionId} not written: {ErrorCode}",
                LogSanitizer.ForLog(target.ParagraphId),
                LogSanitizer.ForLog(target.WorkflowExecutionId),
                result.FirstError.Code);
        }

        return result;
    }

    /// <summary>
    /// Runs <paramref name="write"/> and saves it in one transaction, after locking the paragraph's
    /// row and reading it again: a second writer waits for the first, then reads the first's text.
    /// The revision is built inside, from the row read, so a retried attempt records the right text.
    /// <paramref name="write"/> says whether it changed the content or removed the paragraph, which
    /// makes an open set on the paragraph stale for <paramref name="staleReason"/>, or refuses, which
    /// saves nothing.
    /// </summary>
    private Task<ErrorOr<Success>> WriteAsync(
        ReportParagraph paragraph,
        ParagraphTarget target,
        string? baseSha256,
        Func<string, Error> changed,
        Error removed,
        ReportProposalStaleReason staleReason,
        Func<CancellationToken, Task<ErrorOr<bool>>> write,
        CancellationToken cancellationToken)
    {
        string id = paragraph.Id;
        return _userData.InTransactionAsync<ErrorOr<Success>>(
            async token =>
            {
                int locked = await LockAsync(_userData.Repository<ReportParagraph>().GetAll().Where(row => row.Id == id), token);
                if (locked == 0 || !await _userData.ReloadAsync(paragraph) || paragraph.IsDeleted)
                {
                    return removed;
                }

                string currentBase = BaseOf(paragraph.Content);
                if (baseSha256 is not null && !string.Equals(baseSha256, currentBase, StringComparison.OrdinalIgnoreCase))
                {
                    return changed(currentBase);
                }

                ErrorOr<bool> written = await write(token);
                if (written.IsError)
                {
                    return written.Errors;
                }

                if (written.Value)
                {
                    await MarkOpenSetsStaleAsync(target.OrganizationId, target.WorkflowExecutionId, [id], staleReason, exceptSetId: null, token);
                }

                _ = await _userData.CompleteAsync(token);
                return Result.Success;
            },
            static outcome => !outcome.IsError,
            cancellationToken);
    }

    /// <summary>
    /// Marks stale every open set of the run, but <paramref name="exceptSetId"/>, that changes one of
    /// <paramref name="paragraphIds"/>: its base is gone, so Accept would refuse it.
    /// </summary>
    private Task MarkOpenSetsStaleAsync(
        string organizationId,
        string workflowExecutionId,
        IReadOnlyCollection<string> paragraphIds,
        ReportProposalStaleReason reason,
        string? exceptSetId,
        CancellationToken cancellationToken)
    {
        if (paragraphIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        DateTime now = DateTime.UtcNow;
        string version = ReportProposalSet.NewVersion();
        return _userData.Repository<ReportProposalSet>().GetAll()
            .Where(set => set.OrganizationId == organizationId
                && set.WorkflowExecutionId == workflowExecutionId
                && set.State == ReportProposalSetState.Open
                && set.Id != exceptSetId
                && set.Items.Any(item => item.Kind == ReportProposalItemKind.Paragraph && paragraphIds.Contains(item.TargetId)))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.State, ReportProposalSetState.Stale)
                    .SetProperty(row => row.StaleReason, reason)
                    .SetProperty(row => row.Version, version)
                    .SetProperty(row => row.UpdatedAt, now),
                cancellationToken);
    }

    /// <summary>
    /// Marks an open set stale when Accept found one of its paragraphs moved from the text Inia first
    /// worked on, so later messages stop joining it and the analyst is offered Redo.
    /// </summary>
    private Task<int> MarkMovedStaleAsync(string setId, CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        string version = ReportProposalSet.NewVersion();
        return _userData.Repository<ReportProposalSet>().GetAll()
            .Where(set => set.Id == setId && set.State == ReportProposalSetState.Open)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.State, ReportProposalSetState.Stale)
                    .SetProperty(row => row.StaleReason, ReportProposalStaleReason.ParagraphChanged)
                    .SetProperty(row => row.Version, version)
                    .SetProperty(row => row.UpdatedAt, now),
                cancellationToken);
    }

    /// <summary>The item's figure sources as the revision records them, an analyst's figure with the turn that gave it.</summary>
    private static string? FigureSources(ReportProposalItem item, string turnId)
    {
        if (item.SourcesJson is null)
        {
            return null;
        }

        List<ProposedFigureSource> sources = JsonSerializer.Deserialize<List<ProposedFigureSource>>(item.SourcesJson, JsonSerializerOptions.Web) ?? [];
        return JsonSerializer.Serialize(
            sources.Select(source => source.From == ReportAgentTools.FROM_ANALYST ? source with { TurnId = turnId } : source),
            JsonSerializerOptions.Web);
    }

    /// <summary>Takes the write lock on the rows with an update that changes nothing.</summary>
    private static Task<int> LockAsync(IQueryable<ReportParagraph> rows, CancellationToken cancellationToken)
    {
        return rows.ExecuteUpdateAsync(set => set.SetProperty(row => row.UpdatedAt, row => row.UpdatedAt), cancellationToken);
    }

    /// <summary>
    /// Sets the paragraph's content when <paramref name="content"/> is given, keeping the citations
    /// it shows, among the paragraph's own and then <paramref name="recoverable"/>, and recording on
    /// the revision each of the paragraph's own that it drops. It then stamps the write and adds
    /// <paramref name="revision"/> with the new text.
    /// </summary>
    private void Record(ReportParagraph paragraph, ReportParagraphRevision revision, string? content, IEnumerable<Citation>? recoverable = null)
    {
        if (content is not null)
        {
            List<Citation> before = paragraph.Citations;
            List<Citation> kept = CitationMarkers.KeepShownIn([.. before.Concat(recoverable ?? []).DistinctBy(static citation => citation.Id)], content);
            HashSet<string> keptIds = [.. kept.Select(static citation => citation.Id)];
            revision.DroppedCitations = [.. before.Where(citation => !keptIds.Contains(citation.Id))];
            paragraph.Content = content;
            paragraph.Citations = kept;
        }

        paragraph.UpdatedAt = DateTime.UtcNow;
        paragraph.UpdatedByUserId = revision.UserId;
        revision.NewTitle = paragraph.Title;
        revision.NewSubtitle = paragraph.Subtitle;
        revision.NewContent = paragraph.Content;
        _userData.Repository<ReportParagraphRevision>().Add(revision);
    }

    private static ReportParagraphRevision NewRevision(ReportParagraph paragraph, ParagraphTarget target, ReportParagraphRevisionOrigin origin)
    {
        return new ReportParagraphRevision
        {
            OrganizationId = target.OrganizationId,
            WorkflowExecutionId = target.WorkflowExecutionId,
            ReportParagraphId = paragraph.Id,
            Origin = origin,
            UserId = target.UserId,
            OldTitle = paragraph.Title,
            OldSubtitle = paragraph.Subtitle,
            OldContent = paragraph.Content,
        };
    }
}

/// <summary>The paragraph a write is for, within its run and organization, and the user who writes.</summary>
public sealed record ParagraphTarget(string OrganizationId, string WorkflowExecutionId, string ParagraphId, string UserId);

/// <summary>
/// The fields a hand edit sets; a null field stays as it is. <see cref="BaseSha256"/> is the base the
/// writer saw, or null to write without the check.
/// </summary>
public sealed record ParagraphEdit(
    string? Title,
    string? Subtitle,
    double? Confidence,
    string? Content,
    string? BaseSha256);

/// <summary>A set the analyst decides on, within its run and organization.</summary>
public sealed record SetDecision(string OrganizationId, string WorkflowExecutionId, string SetId, string UserId);

/// <summary>A set the analyst accepts, the version they saw, and whether they confirmed its headline warning.</summary>
public sealed record SetAcceptance(SetDecision Decision, string SeenVersion, bool Confirmed);

/// <summary>A set locked for a decision, the paragraphs it changes, and each of them as read under the lock.</summary>
internal sealed record LockedSet(ReportProposalSet Set, IReadOnlyCollection<string> ParagraphIds, Dictionary<string, ReportParagraph> Paragraphs);
