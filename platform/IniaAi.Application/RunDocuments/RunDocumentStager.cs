using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using IniaAi.Common;
using IniaAi.Common.Extensions;
using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Storage;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.Documents.Enums;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Specifications.Common;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IniaAi.Application.RunDocuments;

/// <summary>
/// Stages a run's documents for an agent: the files its run read and the files it produced, each
/// as the original and as its stored page text with page markers, so the agent greps the text and
/// opens only the pages it needs. Bounded to the organization that owns the run and to the budget
/// the caller passes: what does not fit is listed with its size and the reason.
/// </summary>
public sealed class RunDocumentStager
{
    /// <summary>A page with only the text it reads as, chosen in the database, not every text column.</summary>
    private static readonly Expression<Func<Page, RunDocumentPageRow>> _pageRow = ProjectionExpressions.Of<Page, RunDocumentPageRow>(page => new RunDocumentPageRow(
        page.Id, page.DocumentId, page.PageNumber, page.FilePageNumber, page.Location, page.Status, PageText.Readable.Inline(page)));

    private readonly IUserDataUnitOfWork _userData;
    private readonly IFileStorageManager _storage;
    private readonly ILogger<RunDocumentStager> _logger;

    public RunDocumentStager(IUserDataUnitOfWork userData, IFileStorageManager storage, ILogger<RunDocumentStager> logger)
    {
        _userData = userData;
        _storage = storage;
        _logger = logger;
    }

    /// <summary>The run's documents staged under <paramref name="rules"/>; null when the organization has no such run.</summary>
    public async Task<RunDocumentFiles?> StageAsync(
        string organizationId,
        string executionId,
        RunDocumentBudget budget,
        RunDocumentRules rules,
        CancellationToken cancellationToken)
    {
        return await LoadAsync(organizationId, executionId, rules.ReportReaderView, withPagesOf: null, cancellationToken) is { } documents
            ? await StageAsync(executionId, documents, budget, rules, cancellationToken)
            : null;
    }

    /// <summary>Stages <paramref name="documents"/>, already loaded, under <paramref name="rules"/>.</summary>
    public Task<RunDocumentFiles> StageAsync(
        string executionId,
        IReadOnlyList<RunDocument> documents,
        RunDocumentBudget budget,
        RunDocumentRules rules,
        CancellationToken cancellationToken)
    {
        return RunDocumentFiles.BuildAsync(executionId, documents, budget, rules, ReadAsync, cancellationToken);
    }

    /// <summary>
    /// The run's documents a report's reader sees, so the only ones Inia may read: every file but
    /// those the author hid from the report's outputs, each named as it is staged, with its pages
    /// when <paramref name="withPagesOf"/> asks for them (all when null). Null when the
    /// organization has no such run.
    /// </summary>
    public Task<List<RunDocument>?> ReportDocumentsAsync(
        string organizationId,
        string executionId,
        Func<RunDocument, bool>? withPagesOf,
        CancellationToken cancellationToken)
    {
        return LoadAsync(organizationId, executionId, reportReaderView: true, withPagesOf, cancellationToken);
    }

    /// <summary>
    /// The text of every document of the run, staged or not: each page's text, and each plain-text
    /// original within <paramref name="maxFileBytes"/>. Empty when the organization has no such run.
    /// </summary>
    public async Task<List<string>> TextsAsync(string organizationId, string executionId, long maxFileBytes, CancellationToken cancellationToken)
    {
        if (await LoadAsync(organizationId, executionId, reportReaderView: false, withPagesOf: null, cancellationToken) is not { } documents)
        {
            return [];
        }

        List<string> texts = RunDocumentFiles.PageTexts(documents);
        foreach (RunDocument document in documents.Where(RunDocumentFiles.IsOwnText))
        {
            if (document.SizeBytes <= maxFileBytes && await ReadAsync(document, cancellationToken) is byte[] bytes)
            {
                texts.Add(Encoding.UTF8.GetString(bytes));
            }
        }

        return texts;
    }

    /// <summary>
    /// The run's documents that belong to the organization, inputs then outputs, each with its
    /// pages in order when <paramref name="withPagesOf"/> asks for them; null when the
    /// organization has no such run. A document filed under one of the run's output classes is an
    /// output; the run's own workflow is saved under the run's id. A report's reader view leaves
    /// out every file hidden from the report's outputs.
    /// </summary>
    private async Task<List<RunDocument>?> LoadAsync(
        string organizationId,
        string executionId,
        bool reportReaderView,
        Func<RunDocument, bool>? withPagesOf,
        CancellationToken cancellationToken)
    {
        string? jobId = await _userData.Repository<WorkflowExecution>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.Id == executionId && row.OrganizationId == organizationId)
            .Select(static row => row.JobId)
            .SingleOrDefaultAsync(cancellationToken);
        if (string.IsNullOrEmpty(jobId))
        {
            return null;
        }

        var classes = (await _userData.Repository<DocumentClass>()
            .GetAll()
            .AsNoTracking()
            .Where(documentClass => documentClass.WorkflowId == executionId)
            .Select(static documentClass => new { documentClass.Key, documentClass.DisplayName, documentClass.IsOutputDocument })
            .ToListAsync(cancellationToken))
            .GroupBy(static documentClass => documentClass.Key, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.Ordinal);

        var rows = await _userData.Repository<DocumentInfo>()
            .GetAll()
            .AsNoTracking()
            .Where(DocumentInfo.IsRunInputOf(jobId))
            .Where(info => info.Document != null
                && info.Document.OrganizationId == organizationId
                && info.Document.FileMetadata != null
                && info.Document.FileMetadata.OrganizationId == organizationId)
            .Select(static info => new
            {
                info.DocumentId,
                info.DocumentClass,
                info.ShouldBeDisplayedInOutput,
                info.Document!.Name,
                info.Document.MediaType,
                FileName = info.Document.FileMetadata!.Name,
                info.Document.FileMetadata.Extension,
                info.Document.FileMetadata.SizeBytes,
                info.Document.FileMetadata.StorageProvider,
                info.Document.FileMetadata.ExternalStoragePath,
            })
            .ToListAsync(cancellationToken);

        List<RunDocument> documents = [.. rows
            .GroupBy(static row => row.DocumentId, StringComparer.Ordinal)
            .Where(group => !reportReaderView || group.Any(static row => row.ShouldBeDisplayedInOutput))
            .Select(static group => group.First())
            .Select(row => new RunDocument(
                row.DocumentId,
                NameOf(row.Name, row.FileName, row.Extension),
                row.DocumentClass,
                classes.GetValueOrDefault(row.DocumentClass)?.IsOutputDocument is true,
                row.MediaType.ToContentType(),
                row.SizeBytes,
                [])
            {
                ClassName = classes.GetValueOrDefault(row.DocumentClass)?.DisplayName ?? string.Empty,
                StorageProvider = row.StorageProvider.ToString(),
                StoragePath = row.ExternalStoragePath,
                OrganizationId = organizationId,
            })
            .OrderBy(static document => document.IsOutput)
            .ThenBy(static document => document.Name, StringComparer.OrdinalIgnoreCase)];

        List<string> ids = [.. documents.Where(document => withPagesOf?.Invoke(document) ?? true).Select(static document => document.Id)];
        List<RunDocumentPageRow> pages = ids.Count == 0
            ? []
            : await _userData.Repository<Page>()
                .GetAll()
                .AsNoTracking()
                .Where(page => ids.Contains(page.DocumentId))
                .Select(_pageRow)
                .ToListAsync(cancellationToken);
        Dictionary<string, List<RunDocumentPage>> pagesByDocument = pages
            .GroupBy(static page => page.DocumentId, StringComparer.Ordinal)
            .ToDictionary(
                static group => group.Key,
                static group => group
                    .OrderBy(static page => page.PageNumber)
                    .ThenBy(static page => page.Location)
                    .Select(static page => new RunDocumentPage(page.PageNumber, page.FilePageNumber, page.Location, page.Text)
                    {
                        Id = page.Id,
                        ReadFailed = page.Status == PageStatus.OCRFailed,
                    })
                    .ToList(),
                StringComparer.Ordinal);

        return [.. documents.Select(document => document with { Pages = pagesByDocument.GetValueOrDefault(document.Id) ?? [] })];
    }

    /// <summary>The name a staged document goes by: its file's name with the extension, or the document's own name.</summary>
    internal static string NameOf(string documentName, string? fileName, string? extension)
    {
        return string.IsNullOrWhiteSpace(fileName) ? documentName : Document.FileNameOf(fileName, extension);
    }

    private sealed record RunDocumentPageRow(
        string Id, string DocumentId, int PageNumber, int FilePageNumber, PageLocation Location, PageStatus Status, string? Text);

    /// <summary>The document's stored original; null when it cannot be read.</summary>
    public Task<byte[]?> ReadOriginalAsync(RunDocument document, CancellationToken cancellationToken)
    {
        return ReadAsync(document, cancellationToken);
    }

    /// <summary>The SHA-256, in lowercase hex, of the document's stored original, read as a stream; null when it cannot be read.</summary>
    public async Task<string?> Sha256Async(RunDocument document, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(document.StoragePath) || document.StorageProvider is null || document.OrganizationId is null)
        {
            return null;
        }

        try
        {
            await using Stream content = await _storage.RetrieveFileAsync(
                document.StorageProvider, document.OrganizationId, StorageCategories.Documents, document.StoragePath);
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not read document {DocumentId} to hash it", document.Id);
            return null;
        }
    }

    private async Task<byte[]?> ReadAsync(RunDocument document, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(document.StoragePath) || document.StorageProvider is null || document.OrganizationId is null)
        {
            return null;
        }

        try
        {
            return await _storage.RetrieveFileBytesAsync(
                document.StorageProvider, document.OrganizationId, StorageCategories.Documents, document.StoragePath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not read document {DocumentId} to stage it for an agent", document.Id);
            return null;
        }
    }
}

/// <summary>
/// What one message may still stage for run documents: bytes and files. Shared by every run the
/// message stages, so the start request stays under the runtime's input budget and document count.
/// </summary>
public sealed class RunDocumentBudget
{
    public RunDocumentBudget(long bytes, int files)
    {
        BytesLeft = bytes;
        FilesLeft = files;
    }

    public long BytesLeft { get; private set; }

    public int FilesLeft { get; private set; }

    /// <summary>
    /// The message's budget: the caller's limit, held under what the runtime admits once the turn's
    /// own files and skills are counted, with room left for files added later in the turn.
    /// </summary>
    public static RunDocumentBudget ForMessage(
        long limitBytes,
        IReadOnlyCollection<AgentRunDocument> staged,
        IEnumerable<AgentRunSkillFile> skills)
    {
        long used = staged.Sum(static document => (long)document.Content.Length) + AgentRunInputCapacity.SkillFileBytes(skills);
        long bytes = Math.Min(limitBytes, AgentRunInputCapacity.INPUT_BUDGET_BYTES - used - RunDocumentFiles.RESERVED_BYTES);
        int files = AgentRunInputCapacity.MAX_DOCUMENTS_PER_RUN - staged.Count - RunDocumentFiles.RESERVED_FILES;
        return new RunDocumentBudget(Math.Max(0, bytes), Math.Max(0, files));
    }

    public bool Fits(long bytes)
    {
        return FilesLeft > 0 && bytes <= BytesLeft;
    }

    /// <summary>Counts one staged file when it fits, and says whether it did.</summary>
    public bool TryCharge(long bytes)
    {
        if (!Fits(bytes))
        {
            return false;
        }

        Charge(bytes);
        return true;
    }

    /// <summary>Counts one staged file, whether or not it fit.</summary>
    public void Charge(long bytes)
    {
        BytesLeft -= bytes;
        FilesLeft--;
    }
}

/// <summary>Why a file was left out of a message, worded by <see cref="RunDocumentFiles"/>.</summary>
public enum RunDocumentLeftOut
{
    /// <summary>The platform holds no text for the original.</summary>
    NoText = 0,

    /// <summary>The original is over the caller's per-file limit.</summary>
    OverFileLimit = 1,

    /// <summary>The message's bytes are used up.</summary>
    BudgetUsed = 2,

    /// <summary>The original could not be read from storage.</summary>
    NotReadable = 3,

    /// <summary>The message already carries as many files as it can.</summary>
    FilesUsed = 4,
}

/// <summary>How a caller stages a run's documents.</summary>
/// <param name="MaxFileBytes">The largest original staged.</param>
/// <param name="RequiresText">
/// Stages an original only when the platform holds its text, and collects every document's text.
/// The editor agent needs both: its check of what is copied from a report reads the text of
/// everything the agent reads.
/// </param>
/// <param name="ClassDisplayNames">Names each document's class by the name its reader sees, not by its key.</param>
/// <param name="NoTextReason">Why an original is left out for having no text, when <paramref name="RequiresText"/> is set.</param>
public sealed record RunDocumentRules(
    long MaxFileBytes,
    bool RequiresText,
    bool ClassDisplayNames,
    string? NoTextReason = null)
{
    /// <summary>
    /// Stages what the report's reader sees, for a report turn: no file the author hid from the
    /// report's outputs, and the outputs before the inputs, so an output is not the first left out
    /// when the budget runs short. The editor agent reads every file, inputs first.
    /// </summary>
    public bool ReportReaderView { get; init; }
}

/// <param name="Id">The document's id.</param>
/// <param name="Name">The file name with its extension.</param>
/// <param name="DocumentClass">The class key the run filed it under.</param>
/// <param name="SizeBytes">The stored size.</param>
public sealed record RunDocument(
    string Id,
    string Name,
    string DocumentClass,
    bool IsOutput,
    string MediaType,
    long SizeBytes,
    IReadOnlyList<RunDocumentPage> Pages)
{
    /// <summary>The class's display name; empty when the executed workflow does not define the class.</summary>
    public string ClassName { get; init; } = string.Empty;

    public string? StorageProvider { get; init; }

    public string? StoragePath { get; init; }

    public string? OrganizationId { get; init; }

}

/// <param name="Text">The page as the run read it: its text, or its overview when the page is image-only.</param>
public sealed record RunDocumentPage(int PageNumber, int FilePageNumber, PageLocation Location, string? Text)
{
    public string Id { get; init; } = string.Empty;

    /// <summary>The page of the file: the number a citation names, the page number when the file page is unknown.</summary>
    public int FilePage => FilePageNumber > 0 ? FilePageNumber : PageNumber;

    /// <summary>The reader failed on the page, so the run holds no text for it.</summary>
    public bool ReadFailed { get; init; }
}
