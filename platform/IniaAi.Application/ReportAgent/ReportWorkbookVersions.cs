using System.Globalization;
using System.Text.Json;
using ErrorOr;
using IniaAi.Application.Errors;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Enums;
using IniaAi.Common.Extensions;
using IniaAi.Common.Interfaces;
using IniaAi.Common.Text;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services.Reports;
using IniaAi.Configuration.Storage;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.FileFormats.Excel.CellCheck;
using IniaAi.FileFormats.Word;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The one writer of the versions of a run's output workbook: an accepted set of Inia's, its Undo
/// and a restore all make the next version through the same swap. The swap takes the current
/// document and its Word copy out of the run (<see cref="DocumentInfo.REPLACED_BY_EDIT"/>) with a
/// conditional update that only one writer can win, puts the new version and its Word copy in, and
/// records a <see cref="ReportFileRevision"/>; every open set that changes the replaced document
/// goes stale. Nothing is overwritten and no version is deleted: an accepted pending file becomes a
/// run document of the workbook's class and name, and an Undo or a restore brings an earlier
/// document back into the run. When the run made a Word copy of the workbook, an accepted version
/// gets a new one, made through <see cref="IWorkbookToWordConverter"/> with the organization's
/// footer notice. Logs hold ids and counts only.
/// </summary>
public sealed class ReportWorkbookVersions
{
    public const string ORIGINAL = "original";
    public const string VERSION_NOT_FOUND_CODE = "ReportWorkbook.VersionNotFound";
    public const string NOT_FOUND_CODE = "ReportWorkbook.NotFound";
    public const string CHANGED_CODE = "ReportWorkbook.Changed";
    public const string NOT_CHECKED_CODE = "ReportProposalSet.WorkbookNotChecked";
    public const string WORD_COPY_FAILED_CODE = "ReportWorkbook.WordCopyFailed";
    /// <summary>The prefixes a workbook block gives the two files of an output with no output name: <c>xlsx-{tag}</c> and <c>word-{tag}</c>.</summary>
    private const string WORKBOOK_OUTPUT_PREFIX = "xlsx";
    private const string WORD_OUTPUT_PREFIX = "word";

    public const string BUSY_CODE = "ReportWorkbook.Busy";
    public const string NO_PREVIEW_CODE = "ReportWorkbook.NoPreview";
    public const string PREVIEW_BUSY_CODE = "ReportWorkbook.PreviewBusy";

    private static readonly TimeSpan _previewRetryAfter = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private readonly IUserDataUnitOfWork _userData;
    private readonly IFileStorageManager _storage;
    private readonly IWorkbookToWordConverter _converter;
    private readonly IReportNotice _notice;
    private readonly IDocumentPageCounter _pageCounter;
    private readonly ILogger<ReportWorkbookVersions> _logger;

    public ReportWorkbookVersions(
        IUserDataUnitOfWork userData,
        IFileStorageManager storage,
        IWorkbookToWordConverter converter,
        IReportNotice notice,
        IDocumentPageCounter pageCounter,
        ILogger<ReportWorkbookVersions> logger)
    {
        _userData = userData;
        _storage = storage;
        _converter = converter;
        _notice = notice;
        _pageCounter = pageCounter;
        _logger = logger;
    }

    public static Error NotFound => Error.NotFound(
        NOT_FOUND_CODE, "This workbook is not an output of the report. Open the report again to see its workbooks.");

    public static Error PreviewUnavailable => Error.Conflict(
        NO_PREVIEW_CODE, "The platform could not read the workbook to show a preview of it. Download the workbook and open it in Excel.");

    public static Error PreviewBusy => ServiceUnavailableError.Of(
        PREVIEW_BUSY_CODE, "The platform is preparing as many workbook previews as it can at once. Try again in a few seconds.", _previewRetryAfter);

    private static Error VersionNotFound => Error.NotFound(
        VERSION_NOT_FOUND_CODE, "This version is not among the workbook's versions. Open its versions again to see them.");

    private static Error RestoreChanged => Error.Conflict(
        CHANGED_CODE, "The workbook changed after you opened its versions, so nothing was restored. Open its versions again, then restore if you still want to.");

    private static Error VersionUnavailable => Error.Conflict(
        CHANGED_CODE, "This version of the workbook can no longer be opened, so nothing was restored. Choose another version.");

    private static Error NotChecked(string name) => Error.Conflict(
        NOT_CHECKED_CODE,
        string.Format(CultureInfo.InvariantCulture, "The change to the workbook {0} did not pass the platform's check, so nothing was accepted. Discard these changes, or ask Inia to propose them again.", name));

    private static Error ChangedSinceProposed(string name) => Error.Conflict(
        ReportProposalErrors.SET_CHANGED_CODE,
        string.Format(CultureInfo.InvariantCulture, "The workbook {0} changed since this was proposed, so nothing was accepted. Ask Inia to propose the change again.", name));

    private static Error Busy(string name) => Error.Conflict(
        BUSY_CODE,
        string.Format(CultureInfo.InvariantCulture, "The workbook {0} was being changed at the same moment, so nothing was accepted. Accept again.", name));

    private static Error WordCopyFailed(string name) => Error.Failure(
        WORD_COPY_FAILED_CODE,
        string.Format(CultureInfo.InvariantCulture, "The Word copy of the workbook {0} could not be made from the new version, so nothing was accepted. Accept again; if it fails again, ask Inia to propose the change again.", name));

    /// <summary>
    /// The workbook <paramref name="documentId"/> is a version of, with every version in order and
    /// the current one last; null when it names no output workbook of the run that the report's
    /// reader sees.
    /// </summary>
    public async Task<WorkbookLineage?> LineageAsync(string organizationId, string executionId, string documentId, CancellationToken cancellationToken)
    {
        RunFiles? files = await RunFilesAsync(organizationId, executionId, cancellationToken);
        return files is null ? null : await LineageAsync(files, documentId, cancellationToken);
    }

    /// <summary>
    /// The files of version <paramref name="documentId"/> of a workbook and of
    /// <paramref name="changedDocumentId"/>, which is a pending file made from that version or another
    /// version of the same workbook, with the check of the draft that proposed the second, when one
    /// did. Null when the two are not such a pair. <see cref="ReadPairAsync"/> reads their bytes.
    /// </summary>
    internal async Task<WorkbookPair?> PairAsync(string organizationId, string executionId, string documentId, string changedDocumentId, CancellationToken cancellationToken)
    {
        RunFiles? files = await RunFilesAsync(organizationId, executionId, cancellationToken);
        if (files?.Find(documentId) is not { } first
            || await LineageAsync(files, documentId, cancellationToken) is not { } lineage)
        {
            return null;
        }

        RunFile? changed = lineage.Versions.Any(version => version.DocumentId == changedDocumentId)
            ? files.Find(changedDocumentId)
            : await PendingFileAsync(organizationId, changedDocumentId, madeFromId: documentId, cancellationToken);
        if (changed is null)
        {
            return null;
        }

        List<string> proposals = await _userData.Repository<ReportProposalItem>()
            .GetAll()
            .AsNoTracking()
            .Where(item => item.Kind == ReportProposalItemKind.Workbook
                && item.TargetId == documentId
                && item.Set!.OrganizationId == organizationId
                && item.Set.WorkflowExecutionId == executionId
                && item.NewContent.Contains(changedDocumentId))
            .Select(static item => item.NewContent)
            .ToListAsync(cancellationToken);
        return new WorkbookPair(organizationId, first, changed, proposals
            .Select(static json => ReportWorkbookProposal.FromJson(json)?.Check)
            .FirstOrDefault(check => check?.File?.DocumentId == changedDocumentId));
    }

    /// <summary>The bytes of a pair's two files; null when one can no longer be read.</summary>
    internal async Task<(byte[] Before, byte[] After)?> ReadPairAsync(WorkbookPair pair, CancellationToken cancellationToken)
    {
        return await ReadAsync(pair.OrganizationId, pair.Before, cancellationToken) is { } before
            && await ReadAsync(pair.OrganizationId, pair.After, cancellationToken) is { } after
                ? (before, after)
                : null;
    }

    /// <summary>
    /// Locks, inside the caller's transaction, each workbook that one of
    /// <paramref name="documentIds"/> is a version of, through the row of the run's own document of
    /// it, in id order. Every writer of a workbook's versions takes this lock before any other, so an
    /// Accept, an Undo and a restore of one workbook run one after another and never wait on each
    /// other's sets in a circle.
    /// </summary>
    public async Task LockAsync(string organizationId, string executionId, IReadOnlyCollection<string> documentIds, CancellationToken cancellationToken)
    {
        if (documentIds.Count == 0)
        {
            return;
        }

        string? jobId = await JobIdAsync(organizationId, executionId, cancellationToken);
        if (string.IsNullOrEmpty(jobId))
        {
            return;
        }

        var firstIds = (await _userData.Repository<ReportFileRevision>()
            .GetAll()
            .AsNoTracking()
            .Where(revision => revision.WorkflowExecutionId == executionId
                && revision.OrganizationId == organizationId
                && documentIds.Contains(revision.ReplacementDocumentId))
            .Select(static revision => new { revision.ReplacementDocumentId, revision.FirstDocumentId })
            .ToListAsync(cancellationToken))
            .ToLookup(static row => row.ReplacementDocumentId, static row => row.FirstDocumentId, StringComparer.Ordinal);
        foreach (string firstId in documentIds.Select(id => firstIds[id].FirstOrDefault() ?? id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            _ = await _userData.Repository<DocumentInfo>()
                .GetAll()
                .Where(info => info.JobId == jobId && info.DocumentId == firstId)
                .ExecuteUpdateAsync(info => info.SetProperty(row => row.ShouldUseOcr, row => row.ShouldUseOcr), cancellationToken);
        }
    }

    /// <summary>
    /// Reads and makes, outside the Accept's transaction, what accepting the workbook items of set
    /// <paramref name="decision"/> needs: each pending file's bytes, and a Word copy of each when the
    /// run made one, stored but not yet saved as rows. Nothing is prepared for a set that is not open
    /// or not the caller's, or for an item that did not pass its check: the Accept refuses those.
    /// Bytes stored here are released by <see cref="ReleaseAsync"/> when the Accept does not commit.
    /// </summary>
    public async Task<ErrorOr<PreparedWorkbooks>> PrepareAcceptAsync(SetDecision decision, CancellationToken cancellationToken)
    {
        ReportProposalSet? set = await _userData.Repository<ReportProposalSet>()
            .GetAll()
            .AsNoTracking()
            .Include(static row => row.Items)
            .SingleOrDefaultAsync(
                row => row.Id == decision.SetId
                    && row.OrganizationId == decision.OrganizationId
                    && row.WorkflowExecutionId == decision.WorkflowExecutionId
                    && row.State == ReportProposalSetState.Open,
                cancellationToken);
        List<ReportProposalItem> items = set is null ? [] : [.. set.Items.Where(static item => item.Kind == ReportProposalItemKind.Workbook)];
        string turnId = set?.TurnId ?? string.Empty;
        if (items.Count == 0 || !await _userData.Repository<AgentConversationTurn>().GetAll().AnyAsync(turn => turn.Id == turnId && turn.UserId == decision.UserId, cancellationToken))
        {
            return PreparedWorkbooks.None;
        }

        RunFiles? files = await RunFilesAsync(decision.OrganizationId, decision.WorkflowExecutionId, cancellationToken);
        if (files is null)
        {
            return PreparedWorkbooks.None;
        }

        var prepared = new List<PreparedWorkbook>();
        var stored = new List<NewWordCopy>();
        bool done = false;
        try
        {
            foreach (ReportProposalItem item in items)
            {
                if (ReportWorkbookProposal.FromJson(item.NewContent)?.Check is not { Passed: true, File: { } pending }
                    || await LineageAsync(files, item.TargetId, cancellationToken) is not { } lineage
                    || lineage.Current.DocumentId != item.TargetId
                    || await PendingFileAsync(decision.OrganizationId, pending.DocumentId, madeFromId: null, cancellationToken) is not { } pendingFile)
                {
                    continue;
                }

                byte[]? bytes = await ReadAsync(decision.OrganizationId, pendingFile, cancellationToken);
                if (bytes is null)
                {
                    return Error.Failure(description: string.Format(CultureInfo.InvariantCulture, "The new version of the workbook {0} could not be read, so nothing was accepted. Accept again in a moment.", files.Names.Shown(lineage.Name)));
                }

                int? pages = _pageCounter.Count(bytes, pendingFile.MediaType, pendingFile.FileName + pendingFile.Extension);
                NewWordCopy? word = null;
                if (lineage.Current.WordDocumentId is { } wordId && files.Find(wordId) is { } currentWord)
                {
                    ErrorOr<NewWordCopy> made = await MakeWordCopyAsync(decision.OrganizationId, files, currentWord, bytes, files.Names.Shown(lineage.Name), cancellationToken);
                    if (made.IsError)
                    {
                        return made.Errors;
                    }

                    word = made.Value;
                    stored.Add(word);
                }

                prepared.Add(new PreparedWorkbook(item.Id, pending.DocumentId, pages, word));
            }

            done = true;
            return new PreparedWorkbooks(prepared);
        }
        finally
        {
            if (!done)
            {
                await ReleaseCopiesAsync(stored, mayHaveCommitted: false);
            }
        }
    }

    /// <summary>
    /// Accepts the workbook items of the locked, open <paramref name="set"/>, inside the Accept's
    /// transaction: for each, the pending file becomes the workbook's next version through the swap.
    /// Refuses, writing nothing, an item whose check put a warning at the top of the set when the
    /// Accept did not confirm it, an item that did not pass its check or was not prepared, and a
    /// workbook whose current version is no longer the one the item was checked against. The caller
    /// saves.
    /// </summary>
    public async Task<Error?> AcceptAsync(
        PreparedWorkbooks prepared,
        ReportProposalSet set,
        SetAcceptance acceptance,
        IReadOnlyDictionary<string, string> requests,
        CancellationToken cancellationToken)
    {
        SetDecision decision = acceptance.Decision;
        List<ReportProposalItem> items = [.. set.Items.Where(static item => item.Kind == ReportProposalItemKind.Workbook).OrderBy(static item => item.TargetId, StringComparer.Ordinal)];
        if (items.Count == 0)
        {
            return null;
        }

        RunFiles files = await RunFilesAsync(decision.OrganizationId, decision.WorkflowExecutionId, cancellationToken)
            ?? throw new InvalidOperationException("The run of a locked set has no job.");
        foreach (ReportProposalItem item in items)
        {
            ReportWorkbookProposal? proposal = ReportWorkbookProposal.FromJson(item.NewContent);
            string name = files.Names.Shown(proposal?.WorkbookName ?? string.Empty);
            if (proposal?.Headline().Count > 0 && !acceptance.Confirmed)
            {
                return ReportProposalErrors.SetNeedsConfirmation;
            }

            if (proposal?.Check is not { Passed: true, File: { } pending })
            {
                return NotChecked(name);
            }

            if (await LineageAsync(files, item.TargetId, cancellationToken) is not { } lineage || lineage.Current.DocumentId != item.TargetId)
            {
                return ChangedSinceProposed(name);
            }

            if (prepared.For(item.Id) is not { } ready || ready.PendingDocumentId != pending.DocumentId)
            {
                return await PendingFileAsync(decision.OrganizationId, pending.DocumentId, madeFromId: null, cancellationToken) is null ? NotChecked(name) : Busy(name);
            }

            Document? adopted = await AdoptPendingAsync(decision.OrganizationId, pending.DocumentId, item.TargetId, files.Find(item.TargetId)!, files.JobId, ready, cancellationToken);
            if (adopted is null)
            {
                return NotChecked(name);
            }

            string turnId = item.TurnId ?? set.TurnId;
            var revision = NewRevision(decision.OrganizationId, decision.WorkflowExecutionId, lineage, ReportFileRevisionOrigin.Accept, decision.UserId);
            revision.ReplacementDocumentId = adopted.Id;
            revision.ReplacementWordDocumentId = ready.Word?.Document.Id;
            revision.ProposalSetId = set.Id;
            revision.TurnId = turnId;
            revision.Request = requests.GetValueOrDefault(turnId);
            revision.Explanation = item.Explanation;
            revision.Cells = CellsJson(CellsOf(proposal.Check));
            if (!await SwapOutAsync(files.JobId, lineage, ReportProposalStaleReason.OtherSet, set.Id, cancellationToken))
            {
                return ChangedSinceProposed(name);
            }

            if (ready.Word is { } word)
            {
                word.Info.JobId = files.JobId;
                _userData.FileMetadata.Add(word.File);
                _userData.Documents.Add(word.Document);
                _userData.Repository<DocumentInfo>().Add(word.Info);
            }

            _userData.Repository<ReportFileRevision>().Add(revision);
        }

        return null;
    }

    /// <summary>
    /// Undoes the workbook changes of the accepted <paramref name="set"/>, inside the Undo's
    /// transaction: each workbook whose current version is still the one the Accept made gets the
    /// version before the Accept back as its next version, through the swap. Refuses, writing
    /// nothing, when a workbook got a newer version after the Accept. The caller saves.
    /// </summary>
    public async Task<Error?> UndoAsync(ReportProposalSet set, SetDecision decision, CancellationToken cancellationToken)
    {
        List<ReportFileRevision> accepted = await _userData.Repository<ReportFileRevision>()
            .GetAll()
            .AsNoTracking()
            .Where(revision => revision.ProposalSetId == set.Id
                && revision.WorkflowExecutionId == decision.WorkflowExecutionId
                && revision.Origin == ReportFileRevisionOrigin.Accept)
            .OrderBy(static revision => revision.FirstDocumentId)
            .ToListAsync(cancellationToken);
        if (accepted.Count == 0)
        {
            return null;
        }

        RunFiles files = await RunFilesAsync(decision.OrganizationId, decision.WorkflowExecutionId, cancellationToken)
            ?? throw new InvalidOperationException("The run of a locked set has no job.");
        var undos = new List<(WorkbookLineage Lineage, ReportFileRevision Accepted)>();
        foreach (ReportFileRevision revision in accepted)
        {
            WorkbookLineage? lineage = await LineageAsync(files, revision.FirstDocumentId, cancellationToken);
            if (lineage is null || lineage.Current.Number != revision.Version)
            {
                return ReportProposalErrors.ChangedAfterAccept(lineage is null ? null : files.Names.Shown(lineage.Name));
            }

            undos.Add((lineage, revision));
        }

        foreach ((WorkbookLineage lineage, ReportFileRevision revision) in undos)
        {
            WorkbookVersion before = lineage.Versions[revision.Version - 2];
            if (!await SwapToAsync(files, lineage, before, ReportProposalStaleReason.Restore, cancellationToken))
            {
                return ReportProposalErrors.ChangedAfterAccept(files.Names.Shown(lineage.Name));
            }

            var undo = NewRevision(decision.OrganizationId, decision.WorkflowExecutionId, lineage, ReportFileRevisionOrigin.Undo, decision.UserId);
            undo.ReplacementDocumentId = before.DocumentId;
            undo.ReplacementWordDocumentId = before.WordDocumentId;
            undo.ProposalSetId = set.Id;
            undo.TurnId = revision.TurnId;
            undo.Cells = CellsJson(Invert(CellsOf(revision.Cells)));
            _userData.Repository<ReportFileRevision>().Add(undo);
        }

        return null;
    }

    /// <summary>
    /// Makes a version of a workbook current again as its next version, in one transaction, through
    /// the swap. The restore names the workbook by any of its versions' files. When it names the
    /// version the analyst saw as current, refuses unless that is still the current version.
    /// Restoring the current version writes nothing.
    /// </summary>
    public async Task<ErrorOr<Success>> RestoreAsync(WorkbookRestore restore, CancellationToken cancellationToken)
    {
        ErrorOr<Success> result = await _userData.InTransactionAsync<ErrorOr<Success>>(
            async token =>
            {
                await LockAsync(restore.OrganizationId, restore.WorkflowExecutionId, [restore.DocumentId], token);
                RunFiles? files = await RunFilesAsync(restore.OrganizationId, restore.WorkflowExecutionId, token);
                WorkbookLineage? lineage = files is null ? null : await LineageAsync(files, restore.DocumentId, token);
                if (files is null || lineage is null)
                {
                    return NotFound;
                }

                if (restore.SeenCurrent is int seen && seen != lineage.Current.Number)
                {
                    return RestoreChanged;
                }

                if (lineage.Versions.ElementAtOrDefault(restore.Version - 1) is not { } target)
                {
                    return VersionNotFound;
                }

                if (target.DocumentId == lineage.Current.DocumentId)
                {
                    return Result.Success;
                }

                if (files.Find(target.DocumentId) is null)
                {
                    return VersionUnavailable;
                }

                if (!await SwapToAsync(files, lineage, target, ReportProposalStaleReason.Restore, token))
                {
                    return RestoreChanged;
                }

                var revision = NewRevision(restore.OrganizationId, restore.WorkflowExecutionId, lineage, ReportFileRevisionOrigin.Restore, restore.UserId);
                revision.ReplacementDocumentId = target.DocumentId;
                revision.ReplacementWordDocumentId = target.WordDocumentId;
                revision.RestoredVersion = target.Number;
                revision.Cells = CellsJson(CellsBetween(lineage, lineage.Current.Number, target.Number));
                _userData.Repository<ReportFileRevision>().Add(revision);
                _ = await _userData.CompleteAsync(token);
                return Result.Success;
            },
            static outcome => !outcome.IsError,
            cancellationToken);

        if (result.IsError)
        {
            _logger.LogInformation(
                "Workbook {DocumentId} of execution {ExecutionId} not restored to version {Version}: {ErrorCode}",
                LogSanitizer.ForLog(restore.DocumentId), LogSanitizer.ForLog(restore.WorkflowExecutionId), restore.Version, result.FirstError.Code);
        }

        return result;
    }

    /// <summary>
    /// Deletes the Word copies <paramref name="prepared"/> stored whose rows were not saved. With
    /// <paramref name="mayHaveCommitted"/>, after an Accept that succeeded or threw, it reads each
    /// copy's rows first: an Accept of a set already accepted saves none, and an exception does not
    /// say what committed. Bytes under saved rows, or of a save it cannot read, stay.
    /// </summary>
    public Task ReleaseAsync(PreparedWorkbooks prepared, bool mayHaveCommitted = false)
    {
        return ReleaseCopiesAsync([.. prepared.Items.Select(static item => item.Word).OfType<NewWordCopy>()], mayHaveCommitted);
    }

    private async Task ReleaseCopiesAsync(List<NewWordCopy> copies, bool mayHaveCommitted)
    {
        foreach (NewWordCopy word in copies)
        {
            if (mayHaveCommitted && await SavedAsync(word.Document.Id) is not false)
            {
                continue;
            }

            if (await _storage.ReleaseFileAsync(word.File.StorageProvider.ToString(), word.File.OrganizationId, StorageCategories.Documents, word.File.ExternalStoragePath!) is { } exception)
            {
                _logger.LogWarning(exception, "Could not delete the stored bytes of an unsaved Word copy; the cleanup job reaps it");
            }
        }
    }

    /// <summary>
    /// The input cells that differ between versions <paramref name="from"/> and <paramref name="to"/>
    /// of the workbook, each with its value and formula in <paramref name="from"/> as the old and in
    /// <paramref name="to"/> as the new, read from the revisions between them. A cell changed and
    /// changed back is left out.
    /// </summary>
    public static List<ReportVersionCell> CellsBetween(WorkbookLineage lineage, int from, int to)
    {
        int low = Math.Min(from, to);
        int high = Math.Max(from, to);
        var first = new Dictionary<string, ReportVersionCell>(StringComparer.Ordinal);
        var last = new Dictionary<string, ReportVersionCell>(StringComparer.Ordinal);
        foreach (WorkbookVersion version in lineage.Versions.Where(version => version.Number > low && version.Number <= high))
        {
            foreach (ReportVersionCell cell in CellsOf(version.Revision?.Cells))
            {
                _ = first.TryAdd(cell.Cell, cell);
                last[cell.Cell] = cell;
            }
        }

        var cells = new List<ReportVersionCell>();
        foreach ((string cell, ReportVersionCell earliest) in first)
        {
            ReportVersionCell latest = last[cell];
            ReportVersionCell forward = earliest with { NewValue = latest.NewValue, NewFormula = latest.NewFormula, NewShown = latest.NewShown };
            ReportVersionCell changed = from <= to ? forward : forward.Inverted();
            if (changed.OldValue != changed.NewValue || changed.OldFormula != changed.NewFormula)
            {
                cells.Add(changed);
            }
        }

        return cells;
    }

    /// <summary>The cells a revision recorded; empty for none or unreadable JSON.</summary>
    public static List<ReportVersionCell> CellsOf(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<ReportVersionCell>>(json, _json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IEnumerable<ReportVersionCell> CellsOf(ReportWorkbookCheck check)
    {
        Dictionary<string, ReportShownValue> shown = check.ShownByCell();
        return check.Cells.Select(cell => new ReportVersionCell(cell.Cell, cell.OldValue, cell.OldFormula, cell.NewValue, cell.NewFormula)
        {
            OldShown = shown.GetValueOrDefault(cell.Cell)?.OldValue,
            NewShown = shown.GetValueOrDefault(cell.Cell)?.NewValue,
            Row = check.RowLabels.GetValueOrDefault(cell.Cell),
            Column = check.ColumnHeadings.GetValueOrDefault(cell.Cell),
        });
    }

    private static string CellsJson(IEnumerable<ReportVersionCell> cells)
    {
        return JsonSerializer.Serialize(cells.ToList(), _json);
    }

    private static IEnumerable<ReportVersionCell> Invert(IEnumerable<ReportVersionCell> cells)
    {
        return cells.Select(static cell => cell.Inverted());
    }

    private static ReportFileRevision NewRevision(string organizationId, string executionId, WorkbookLineage lineage, ReportFileRevisionOrigin origin, string userId)
    {
        return new ReportFileRevision
        {
            OrganizationId = organizationId,
            WorkflowExecutionId = executionId,
            DocumentClass = lineage.DocumentClass,
            FirstDocumentId = lineage.FirstDocumentId,
            Version = lineage.Current.Number + 1,
            ReplacedDocumentId = lineage.Current.DocumentId,
            ReplacedWordDocumentId = lineage.Current.WordDocumentId,
            Origin = origin,
            UserId = userId,
        };
    }

    /// <summary>
    /// Takes the workbook's current version and its Word copy out of the run, but only while the
    /// current version is still run input: false when another writer took it out first, so only
    /// one writer can make the next version. Every other open set that changes the current version
    /// goes stale for <paramref name="staleReason"/>.
    /// </summary>
    private async Task<bool> SwapOutAsync(string jobId, WorkbookLineage lineage, ReportProposalStaleReason staleReason, string? exceptSetId, CancellationToken cancellationToken)
    {
        string current = lineage.Current.DocumentId;
        DateTime now = DateTime.UtcNow;
        int excluded = await ExcludeAsync(jobId, current, now, cancellationToken);
        if (excluded == 0)
        {
            return false;
        }

        if (lineage.Current.WordDocumentId is { } word)
        {
            _ = await ExcludeAsync(jobId, word, now, cancellationToken);
        }

        string version = ReportProposalSet.NewVersion();
        _ = await _userData.Repository<ReportProposalSet>()
            .GetAll()
            .Where(set => set.OrganizationId == lineage.OrganizationId
                && set.WorkflowExecutionId == lineage.WorkflowExecutionId
                && set.State == ReportProposalSetState.Open
                && set.Id != exceptSetId
                && set.Items.Any(item => item.Kind == ReportProposalItemKind.Workbook && item.TargetId == current))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.State, ReportProposalSetState.Stale)
                    .SetProperty(row => row.StaleReason, staleReason)
                    .SetProperty(row => row.Version, version)
                    .SetProperty(row => row.UpdatedAt, now),
                cancellationToken);
        return true;
    }

    /// <summary>Swaps the current version out and brings <paramref name="target"/>, an earlier version, and its Word copy back into the run.</summary>
    private async Task<bool> SwapToAsync(RunFiles files, WorkbookLineage lineage, WorkbookVersion target, ReportProposalStaleReason staleReason, CancellationToken cancellationToken)
    {
        if (!await SwapOutAsync(files.JobId, lineage, staleReason, exceptSetId: null, cancellationToken))
        {
            return false;
        }

        string[] documentIds = target.WordDocumentId is { } word ? [target.DocumentId, word] : [target.DocumentId];
        List<DocumentInfo> rows = await _userData.Repository<DocumentInfo>()
            .GetAll()
            .Where(info => info.JobId == files.JobId && documentIds.Contains(info.DocumentId))
            .ToListAsync(cancellationToken);
        if (!rows.Any(row => row.DocumentId == target.DocumentId))
        {
            return false;
        }

        foreach (DocumentInfo row in rows)
        {
            row.IncludeInRun();
        }

        return true;
    }

    private Task<int> ExcludeAsync(string jobId, string documentId, DateTime now, CancellationToken cancellationToken)
    {
        return _userData.Repository<DocumentInfo>()
            .GetAll()
            .Where(info => info.JobId == jobId && info.DocumentId == documentId && info.ExcludedAt == null)
            .ExecuteUpdateAsync(
                info => info
                    .SetProperty(row => row.ExcludedAt, now)
                    .SetProperty(row => row.ExclusionReason, DocumentInfo.REPLACED_BY_EDIT),
                cancellationToken);
    }

    /// <summary>
    /// Makes the pending file a run document of the replaced workbook's class and name: it loses
    /// its pending mark and its link to the workbook it was made from, since a revision now records
    /// that, and gets a row of the run's job that shows in the outputs as the replaced one did.
    /// Null when the pending file is gone or is not one made from <paramref name="workbookId"/>.
    /// </summary>
    private async Task<Document?> AdoptPendingAsync(
        string organizationId,
        string pendingId,
        string workbookId,
        RunFile replaced,
        string jobId,
        PreparedWorkbook ready,
        CancellationToken cancellationToken)
    {
        Document? pending = await _userData.Repository<Document>()
            .GetAll()
            .Include(static document => document.FileMetadata)
            .SingleOrDefaultAsync(
                document => document.Id == pendingId
                    && document.OrganizationId == organizationId
                    && document.MadeFromDocumentId == workbookId
                    && document.Sources.Contains(Document.PENDING_WORKBOOK_SOURCE),
                cancellationToken);
        if (pending?.FileMetadata is null)
        {
            return null;
        }

        pending.Sources = [];
        pending.MadeFromDocumentId = null;
        pending.Name = replaced.Name;
        pending.Class = replaced.DocumentClass;
        pending.CountedPages = ready.CountedPages;
        pending.FileMetadata.Name = replaced.FileName;
        _userData.Repository<DocumentInfo>().Add(new DocumentInfo(pending.Id)
        {
            JobId = jobId,
            DocumentClass = replaced.DocumentClass,
            ShouldBeDisplayedInOutput = replaced.Displayed,
        });
        return pending;
    }

    private async Task<ErrorOr<NewWordCopy>> MakeWordCopyAsync(string organizationId, RunFiles files, RunFile current, byte[] workbook, string name, CancellationToken cancellationToken)
    {
        byte[] docx;
        try
        {
            string? footer = await _notice.FooterAsync(organizationId, cancellationToken);
            docx = _converter.ConvertToWord(workbook, footer);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Could not make the Word copy of workbook version for execution {ExecutionId}", LogSanitizer.ForLog(files.ExecutionId));
            return WordCopyFailed(name);
        }

        if (docx.Length == 0)
        {
            return WordCopyFailed(name);
        }

        string fileName = current.FileName + current.Extension;
        int? countedPages = _pageCounter.Count(docx, current.MediaType, fileName);
        StorageProvider provider = _storage.GetProviderForTenant(organizationId);
        var file = new FileMetadata(organizationId, fileName, docx.Length, provider);
        using (var stream = new MemoryStream(docx, writable: false))
        {
            file.ExternalStoragePath = await _storage.StoreFileAsync(provider, organizationId, StorageCategories.Documents, file.Id, stream, current.MediaType.ToContentType());
        }

        var document = new Document(file, current.MediaType)
        {
            OrganizationId = organizationId,
            Name = current.Name,
            Class = current.DocumentClass,
            CountedPages = countedPages,
        };
        var info = new DocumentInfo(document.Id)
        {
            DocumentClass = current.DocumentClass,
            ShouldBeDisplayedInOutput = current.Displayed,
        };
        return new NewWordCopy(file, document, info);
    }

    private async Task<bool?> SavedAsync(string documentId)
    {
        try
        {
            return await _userData.Repository<Document>().GetAll().AsNoTracking().AnyAsync(document => document.Id == documentId, CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not read whether Word copy {DocumentId} was saved; its stored bytes stay", LogSanitizer.ForLog(documentId));
            return null;
        }
    }

    private async Task<byte[]?> ReadAsync(string organizationId, RunFile file, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(file.StoragePath))
        {
            return null;
        }

        try
        {
            return await _storage.RetrieveFileBytesAsync(file.StorageProvider.ToString(), organizationId, StorageCategories.Documents, file.StoragePath);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "Could not read workbook document {DocumentId}", LogSanitizer.ForLog(file.DocumentId));
            return null;
        }
    }

    private Task<string?> JobIdAsync(string organizationId, string executionId, CancellationToken cancellationToken)
    {
        return _userData.Repository<WorkflowExecution>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.Id == executionId && row.OrganizationId == organizationId)
            .Select(static row => row.JobId)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>A pending file of the organization, which has no row of a job; with <paramref name="madeFromId"/>, only one made from that document.</summary>
    private Task<RunFile?> PendingFileAsync(string organizationId, string documentId, string? madeFromId, CancellationToken cancellationToken)
    {
        return _userData.Repository<Document>()
            .GetAll()
            .AsNoTracking()
            .Where(document => document.Id == documentId
                && document.OrganizationId == organizationId
                && (madeFromId == null || document.MadeFromDocumentId == madeFromId)
                && document.FileMetadata != null
                && document.Sources.Contains(Document.PENDING_WORKBOOK_SOURCE))
            .Select(static document => new RunFile(
                document.Id,
                string.Empty,
                false,
                false,
                document.MediaType,
                document.Name,
                document.FileMetadata!.Name,
                document.FileMetadata.Extension,
                document.CreatedAt,
                document.FileMetadata.StorageProvider,
                document.FileMetadata.ExternalStoragePath))
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>The run's job and every file of it the organization holds, run input or not, with the run's output classes.</summary>
    private async Task<RunFiles?> RunFilesAsync(string organizationId, string executionId, CancellationToken cancellationToken)
    {
        string? jobId = await JobIdAsync(organizationId, executionId, cancellationToken);
        if (string.IsNullOrEmpty(jobId))
        {
            return null;
        }

        HashSet<string> outputClasses = [.. await _userData.Repository<DocumentClass>()
            .GetAll()
            .AsNoTracking()
            .Where(documentClass => documentClass.WorkflowId == executionId && documentClass.IsOutputDocument)
            .Select(static documentClass => documentClass.Key)
            .ToListAsync(cancellationToken)];
        List<RunFile> files = await _userData.Repository<DocumentInfo>()
            .GetAll()
            .AsNoTracking()
            .Where(info => info.JobId == jobId
                && info.Document != null
                && info.Document.OrganizationId == organizationId
                && info.Document.FileMetadata != null)
            .OrderBy(static info => info.CreatedAt)
            .Select(static info => new RunFile(
                info.DocumentId,
                info.DocumentClass,
                info.ExcludedAt == null,
                info.ShouldBeDisplayedInOutput,
                info.Document!.MediaType,
                info.Document.Name,
                info.Document.FileMetadata!.Name,
                info.Document.FileMetadata.Extension,
                info.CreatedAt,
                info.Document.FileMetadata.StorageProvider,
                info.Document.FileMetadata.ExternalStoragePath))
            .ToListAsync(cancellationToken);
        return new RunFiles(executionId, organizationId, jobId, outputClasses, files);
    }

    /// <summary>
    /// The workbook <paramref name="documentId"/> is a version of: read from the run's revisions
    /// when it has some, else the run's own output workbook and its Word copy (<see cref="WordCopyOf"/>).
    /// </summary>
    private async Task<WorkbookLineage?> LineageAsync(RunFiles files, string documentId, CancellationToken cancellationToken)
    {
        List<ReportFileRevision> revisions = await _userData.Repository<ReportFileRevision>()
            .GetAll()
            .AsNoTracking()
            .Where(revision => revision.WorkflowExecutionId == files.ExecutionId && revision.OrganizationId == files.OrganizationId)
            .ToListAsync(cancellationToken);
        string? firstId = revisions
            .Where(revision => revision.FirstDocumentId == documentId || revision.ReplacementDocumentId == documentId)
            .Select(static revision => revision.FirstDocumentId)
            .FirstOrDefault();
        firstId ??= documentId;
        if (files.Find(firstId) is not { } first
            || !first.MediaType.IsWorkbook()
            || !first.Displayed
            || !files.OutputClasses.Contains(first.DocumentClass))
        {
            return null;
        }

        List<ReportFileRevision> own = [.. revisions.Where(revision => revision.FirstDocumentId == firstId).OrderBy(static revision => revision.Version)];
        string? firstWord = own.Count > 0 ? own[0].ReplacedWordDocumentId : WordCopyOf(files, first);
        var versions = new List<WorkbookVersion>
        {
            new(1, first.DocumentId, firstWord, first.CreatedAt, null),
        };
        foreach (ReportFileRevision revision in own)
        {
            versions.Add(new WorkbookVersion(versions.Count + 1, revision.ReplacementDocumentId, revision.ReplacementWordDocumentId, revision.CreatedAt, revision));
        }

        if (files.Find(versions[^1].DocumentId) is not { Included: true })
        {
            return null;
        }

        return new WorkbookLineage(files.OrganizationId, files.ExecutionId, firstId, first.DocumentClass, first.FileName + first.Extension, versions);
    }

    /// <summary>
    /// The Word copy the run's block made of <paramref name="workbook"/>: the included Word document
    /// of its class that the same block named, <c>word-{tag}</c> beside <c>xlsx-{tag}</c>, or the
    /// block's output name for both. Null when there is none, or when the match is not one workbook
    /// to one Word copy, since a copy made from another workbook must never be replaced.
    /// </summary>
    private static string? WordCopyOf(RunFiles files, RunFile workbook)
    {
        string key = OutputKey(workbook.FileName, WORKBOOK_OUTPUT_PREFIX);
        List<RunFile> copies = [.. files.All.Where(file => file.Included
            && file.DocumentClass == workbook.DocumentClass
            && file.MediaType == MediaType.ApplicationVndOpenXmlFormatsOfficedocumentWordprocessingmlDocument
            && OutputKey(file.FileName, WORD_OUTPUT_PREFIX) == key)];
        int workbooks = files.All.Count(file => file.Included
            && file.DocumentClass == workbook.DocumentClass
            && file.MediaType.IsWorkbook()
            && OutputKey(file.FileName, WORKBOOK_OUTPUT_PREFIX) == key);
        return copies.Count == 1 && workbooks == 1 ? copies[0].DocumentId : null;
    }

    /// <summary>A generated file's stem without the <paramref name="prefix"/> its block gives an unnamed output.</summary>
    private static string OutputKey(string stem, string prefix)
    {
        string tagged = prefix + "-";
        return stem.StartsWith(tagged, StringComparison.Ordinal) ? stem[tagged.Length..] : stem;
    }

    /// <summary>One file of a run's job, run input or not.</summary>
    internal sealed record RunFile(
        string DocumentId,
        string DocumentClass,
        bool Included,
        bool Displayed,
        MediaType MediaType,
        string Name,
        string FileName,
        string Extension,
        DateTime CreatedAt,
        StorageProvider StorageProvider,
        string? StoragePath);

    private sealed class RunFiles(string executionId, string organizationId, string jobId, HashSet<string> outputClasses, List<RunFile> all)
    {
        public string ExecutionId { get; } = executionId;

        public string OrganizationId { get; } = organizationId;

        public string JobId { get; } = jobId;

        public HashSet<string> OutputClasses { get; } = outputClasses;

        public List<RunFile> All { get; } = all;

        /// <summary>The names of the run's files as the analyst reads them.</summary>
        public ReportFileNames Names { get; } = ReportFileNames.Of(all.Where(static file => file.Included).Select(static file => RunDocumentStager.NameOf(file.Name, file.FileName, file.Extension)));

        public RunFile? Find(string documentId)
        {
            return All.Find(file => file.DocumentId == documentId);
        }
    }
}

/// <summary>A workbook of a run across its versions, the current one last.</summary>
/// <param name="FirstDocumentId">The run's own document of the workbook, which names it across its versions.</param>
/// <param name="Name">The workbook's file name with its extension.</param>
public sealed record WorkbookLineage(string OrganizationId, string WorkflowExecutionId, string FirstDocumentId, string DocumentClass, string Name, IReadOnlyList<WorkbookVersion> Versions)
{
    public WorkbookVersion Current => Versions[^1];
}

/// <summary>One version of a workbook: its document, its Word copy, when it was made and the revision that made it (null for version 1).</summary>
public sealed record WorkbookVersion(int Number, string DocumentId, string? WordDocumentId, DateTime At, ReportFileRevision? Revision);

/// <summary>Two files of one workbook, and what the platform found when it checked the later one; null when no draft proposed it.</summary>
internal sealed record WorkbookPair(string OrganizationId, ReportWorkbookVersions.RunFile Before, ReportWorkbookVersions.RunFile After, ReportWorkbookCheck? Check);

/// <summary>A restore of version <paramref name="Version"/> of the workbook <paramref name="DocumentId"/> is a version of.</summary>
/// <param name="SeenCurrent">The version the analyst saw as current, or null to restore without the check.</param>
public sealed record WorkbookRestore(string OrganizationId, string WorkflowExecutionId, string DocumentId, int Version, int? SeenCurrent, string UserId);

/// <summary>What an Accept of a set's workbook items needs, made before its transaction.</summary>
public sealed record PreparedWorkbooks(IReadOnlyList<PreparedWorkbook> Items)
{
    public static PreparedWorkbooks None { get; } = new([]);

    public PreparedWorkbook? For(string itemId)
    {
        return Items.FirstOrDefault(item => item.ItemId == itemId);
    }
}

/// <summary>One workbook item ready to accept: its pending file, its page count, and its Word copy when the run made one.</summary>
public sealed record PreparedWorkbook(string ItemId, string PendingDocumentId, int? CountedPages, NewWordCopy? Word);

/// <summary>A Word copy made for a new version, stored, with its rows built but not saved.</summary>
public sealed record NewWordCopy(FileMetadata File, Document Document, DocumentInfo Info);
