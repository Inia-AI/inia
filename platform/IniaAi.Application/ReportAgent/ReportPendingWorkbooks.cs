using System.Runtime.InteropServices;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Enums;
using IniaAi.Common.Extensions;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Text;
using IniaAi.Configuration.Storage;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.FileFormats.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The workbooks Inia proposed and the platform checked, kept in the organization's file store as
/// the run keeps its output documents, but with no link to the run's job: a pending file downloads
/// through the organization's file route and is not part of the run until it is accepted. It names
/// the workbook it was made from, so the file route refuses it whenever it refuses that workbook's
/// report, and it carries <see cref="Document.PENDING_WORKBOOK_SOURCE"/>, so no document list shows
/// it. A pending file that a later proposal replaces, or whose set is discarded or goes with its
/// conversation, is deleted permanently, unless a run already reads it. A file left behind anyway is
/// swept once no set names it (<see cref="DeleteOrphansAsync"/>).
/// </summary>
public sealed class ReportPendingWorkbooks
{
    private const string XLSX = ".xlsx";
    private const string XLSM = ".xlsm";
    private const int MAX_ORPHANS_PER_SWEEP = 200;

    /// <summary>How old a pending file no set names must be, so a check that is still saving its file never loses it.</summary>
    private static readonly TimeSpan _orphanAge = TimeSpan.FromDays(1);

    private readonly IUserDataUnitOfWork _userData;
    private readonly IFileStorageManager _storage;
    private readonly ILogger<ReportPendingWorkbooks> _logger;

    public ReportPendingWorkbooks(IUserDataUnitOfWork userData, IFileStorageManager storage, ILogger<ReportPendingWorkbooks> logger)
    {
        _userData = userData;
        _storage = storage;
        _logger = logger;
    }

    /// <summary>
    /// Stores <paramref name="content"/>, with <c>fullCalcOnLoad</c> set so Excel recalculates it on
    /// open (<see cref="WorkbookCalculation.WithFullCalculationOnLoad"/>), in the organization's file
    /// store, and builds the rows of a pending file named as <paramref name="original"/> is, with the
    /// extension its type gives, never the name Inia chose. The stored file is the one the analyst
    /// downloads and, once accepted, the run's new version. The rows are not saved: <see cref="Add"/>
    /// adds them to the caller's transaction, and <see cref="ReleaseAsync(PendingUpload)"/> deletes
    /// the bytes when that transaction does not commit.
    /// </summary>
    public async Task<PendingUpload> UploadAsync(
        string organizationId,
        RunDocument original,
        ReadOnlyMemory<byte> content,
        string sha256,
        MediaType mediaType,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StorageProvider provider = _storage.GetProviderForTenant(organizationId);
        string stem = Path.GetFileNameWithoutExtension(original.Name);
        using MemoryStream stored = WorkbookCalculation.WithFullCalculationOnLoad(ArrayOf(content));
        var file = new FileMetadata(organizationId, stem + ExtensionOf(mediaType), stored.Length, provider);
        string contentType = mediaType.ToContentType();
        file.ExternalStoragePath = await _storage.StoreFileAsync(
            provider, organizationId, StorageCategories.Documents, file.Id, stored, contentType);

        var document = new Document(file, mediaType)
        {
            OrganizationId = organizationId,
            Name = stem,
            MadeFromDocumentId = original.Id,
            Sources = [Document.PENDING_WORKBOOK_SOURCE],
        };
        return new PendingUpload(file, document, new ReportPendingWorkbook(document.Id, sha256, stored.Length, contentType));
    }

    /// <summary>Adds the rows of <paramref name="upload"/> to the unit of work, for the caller to save.</summary>
    public void Add(PendingUpload upload)
    {
        _userData.FileMetadata.Add(upload.File);
        _userData.Documents.Add(upload.Document);
    }

    /// <summary>
    /// Whether the rows of <paramref name="upload"/> are saved, read again from the database and not
    /// from the change tracker, for a caller whose save threw and so cannot tell whether it
    /// committed; null when the read fails as well.
    /// </summary>
    public async Task<bool?> SavedAsync(PendingUpload upload)
    {
        string documentId = upload.Document.Id;
        try
        {
            return await _userData.Repository<Document>()
                .GetAll()
                .AsNoTracking()
                .AnyAsync(document => document.Id == documentId, CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not read whether pending workbook {DocumentId} was saved; its stored bytes stay", LogSanitizer.ForLog(documentId));
            return null;
        }
    }

    /// <summary>Deletes the stored bytes of an upload whose rows were never saved.</summary>
    public async Task ReleaseAsync(PendingUpload upload)
    {
        await ReleaseAsync(upload.File.OrganizationId, upload.File.StorageProvider.ToString(), upload.File.ExternalStoragePath);
    }

    /// <summary>
    /// Marks for permanent deletion the pending files of <paramref name="documentIds"/> that the
    /// organization holds and that no run reads, for the caller to save, and returns their stored
    /// bytes, which <see cref="ReleaseAsync(string, IReadOnlyList{StoredBytes})"/> deletes once the
    /// save committed.
    /// </summary>
    public async Task<IReadOnlyList<StoredBytes>> RemoveAsync(string organizationId, IReadOnlyCollection<string> documentIds, CancellationToken cancellationToken)
    {
        if (documentIds.Count == 0)
        {
            return [];
        }

        IQueryable<DocumentInfo> readByRuns = _userData.Repository<DocumentInfo>().GetAll();
        List<Document> documents = await _userData.Repository<Document>()
            .GetAll()
            .Include(static document => document.FileMetadata)
            .Where(document => documentIds.Contains(document.Id)
                && document.OrganizationId == organizationId
                && document.Sources.Contains(Document.PENDING_WORKBOOK_SOURCE)
                && !readByRuns.Any(info => info.DocumentId == document.Id))
            .ToListAsync(cancellationToken);
        var stored = new List<StoredBytes>();
        foreach (Document document in documents)
        {
            if (document.FileMetadata is { ExternalStoragePath: { Length: > 0 } path } metadata)
            {
                stored.Add(new StoredBytes(metadata.StorageProvider.ToString(), path));
            }

            _userData.Documents.HardRemove(document);
            if (document.FileMetadata is not null)
            {
                _userData.FileMetadata.HardRemove(document.FileMetadata);
            }
        }

        return stored;
    }

    /// <summary>Deletes stored bytes whose rows a committed save removed. Never throws: bytes it cannot delete are left to the cleanup job.</summary>
    public async Task ReleaseAsync(string organizationId, IReadOnlyList<StoredBytes> stored)
    {
        foreach (StoredBytes bytes in stored)
        {
            await ReleaseAsync(organizationId, bytes.Provider, bytes.Path);
        }

        if (stored.Count > 0)
        {
            _logger.LogInformation("Deleted {Count} pending workbook(s) of Inia's in OrganizationId {OrganizationId}", stored.Count, organizationId);
        }
    }

    /// <summary>
    /// Deletes the pending files of <paramref name="documentIds"/> permanently, rows and stored bytes,
    /// in a transaction of its own. A failure is logged and leaves the files in place: a file left
    /// behind costs storage, while the change that replaced it is already saved.
    /// </summary>
    public async Task DeleteAsync(string organizationId, IReadOnlyCollection<string> documentIds)
    {
        if (documentIds.Count == 0)
        {
            return;
        }

        try
        {
            IReadOnlyList<StoredBytes> stored = await _userData.InTransactionAsync(
                async token =>
                {
                    IReadOnlyList<StoredBytes> removed = await RemoveAsync(organizationId, documentIds, token);
                    _ = await _userData.CompleteAsync(token);
                    return removed;
                },
                static _ => true,
                CancellationToken.None);
            await ReleaseAsync(organizationId, stored);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not delete {Count} pending workbook(s) of Inia's in OrganizationId {OrganizationId}", documentIds.Count, organizationId);
        }
    }

    /// <summary>
    /// Deletes the pending files of the conversation's sets, for a conversation about to be deleted.
    /// An accepted workbook is no longer pending, so it stays.
    /// </summary>
    public async Task DeleteOfConversationAsync(string organizationId, string conversationId, CancellationToken cancellationToken)
    {
        List<string> contents = await _userData.Repository<ReportProposalItem>()
            .GetAll()
            .AsNoTracking()
            .Where(item => item.Kind == ReportProposalItemKind.Workbook && item.Set!.ConversationId == conversationId)
            .Select(static item => item.NewContent)
            .ToListAsync(cancellationToken);
        await DeleteAsync(organizationId, DocumentIdsIn(contents));
    }

    /// <summary>
    /// Deletes the oldest pending files that no workbook item names and no run reads, such as those
    /// of a report deleted with its conversation, up to <see cref="MAX_ORPHANS_PER_SWEEP"/>.
    /// </summary>
    public async Task DeleteOrphansAsync(CancellationToken cancellationToken)
    {
        DateTime storedBefore = DateTime.UtcNow - _orphanAge;
        IQueryable<DocumentInfo> readByRuns = _userData.Repository<DocumentInfo>().GetAll();
        IQueryable<ReportProposalItem> workbooks = _userData.Repository<ReportProposalItem>().GetAll()
            .Where(static item => item.Kind == ReportProposalItemKind.Workbook || item.Kind == ReportProposalItemKind.CheckedDraft);
        var orphans = await _userData.Repository<Document>()
            .GetAll()
            .AsNoTracking()
            .Where(document => document.CreatedAt < storedBefore
                && document.Sources.Contains(Document.PENDING_WORKBOOK_SOURCE)
                && !readByRuns.Any(info => info.DocumentId == document.Id)
                && !workbooks.Any(item => item.NewContent.Contains(document.Id)))
            .OrderBy(static document => document.CreatedAt)
            .Take(MAX_ORPHANS_PER_SWEEP)
            .Select(static document => new { document.Id, document.OrganizationId })
            .ToListAsync(cancellationToken);
        foreach (var organization in orphans.GroupBy(static orphan => orphan.OrganizationId, StringComparer.Ordinal))
        {
            await DeleteAsync(organization.Key, [.. organization.Select(static orphan => orphan.Id)]);
        }
    }

    /// <summary>The pending files the workbook items of <paramref name="contents"/> name (<see cref="ReportWorkbookProposal.PendingDocumentIds"/>).</summary>
    public static List<string> DocumentIdsIn(IEnumerable<string> contents)
    {
        return [.. contents
            .Select(ReportWorkbookProposal.FromJson)
            .OfType<ReportWorkbookProposal>()
            .SelectMany(static proposal => proposal.PendingDocumentIds())
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The pending files <paramref name="before"/> names and <paramref name="after"/>, which replaced it, does not.</summary>
    public static List<string> DocumentIdsDropped(string before, string after)
    {
        return [.. DocumentIdsIn([before]).Except(DocumentIdsIn([after]), StringComparer.Ordinal)];
    }

    /// <summary>The extension a workbook of <paramref name="mediaType"/> is saved with.</summary>
    public static string ExtensionOf(MediaType mediaType)
    {
        return mediaType == MediaType.ApplicationVndMsExcelSheetMacroEnabled12 ? XLSM : XLSX;
    }

    private async Task ReleaseAsync(string organizationId, string provider, string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        if (await _storage.ReleaseFileAsync(provider, organizationId, StorageCategories.Documents, path) is { } exception)
        {
            _logger.LogWarning(exception, "Could not delete a pending workbook's stored bytes at {Provider}; the cleanup job reaps it", provider);
        }
    }

    /// <summary>The array behind <paramref name="content"/>, with no copy when it is a whole array.</summary>
    private static byte[] ArrayOf(ReadOnlyMemory<byte> content)
    {
        return MemoryMarshal.TryGetArray(content, out ArraySegment<byte> segment) && segment is { Array: not null, Offset: 0 } && segment.Count == segment.Array.Length
            ? segment.Array
            : content.ToArray();
    }
}

/// <summary>A checked workbook's stored bytes, with the rows of its pending file built but not saved.</summary>
public sealed record PendingUpload(FileMetadata File, Document Document, ReportPendingWorkbook Pending);

/// <summary>Where a pending file's bytes are stored.</summary>
public sealed record StoredBytes(string Provider, string Path);
