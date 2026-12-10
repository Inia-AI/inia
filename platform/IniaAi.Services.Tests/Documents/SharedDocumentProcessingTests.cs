using IniaAi.Common.Enums;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Persistence.UserData.Repositories;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing.DependencyInjection;
using IniaAi.Testing.DependencyInjection.Mocks;
using IniaAi.Testing.Documents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServiceProvider = Microsoft.Extensions.DependencyInjection.ServiceProvider;

namespace IniaAi.Services.Tests.Documents;

/// <summary>
/// Two runs sent the same file share one stored document, and each run reads it before either
/// has processed it. Against SQLite, a relational store, as PostgreSQL is in production: both runs
/// finish, and the document keeps one page per page of the file, each with one overview and one
/// embedding vector.
/// </summary>
public sealed class SharedDocumentProcessingTests : IClassFixture<DocumentsFixture>, IDisposable
{
    private const string FILE_NAME = "annual-report.pdf";
    private const string OVERVIEW = "An overview of the page.";
    private const string ANSWER = $"<answer>{OVERVIEW}</answer>";

    private static readonly string[] _pageTexts =
    [
        "The group's revenue rose by twelve percent, and its operating margin held at nine percent across the year.",
        "Net debt fell to two point one billion as the group repaid the bonds that fell due in the spring.",
        "The board proposes a final dividend of forty cents a share, payable to holders on the register in June.",
    ];

    private static readonly TimeSpan _signalLimit = TimeSpan.FromSeconds(30);

    private static readonly PageOverviewPrompts _earlierPrompts = Prompts("You summarise pages for an earlier workflow.");
    private static readonly PageOverviewPrompts _runPrompts = Prompts("You summarise pages of an annual report.");
    private static readonly PageOverviewPrompts _otherRunPrompts = Prompts("You summarise pages for a credit review.");

    private readonly DocumentsFixture _fixture;
    private readonly ITestOutputHelper _output;
    private readonly ServiceProvider _database;
    private readonly Organization _organization = new("Shared document owner");
    private readonly byte[] _report = PdfFixtures.Pages(_pageTexts);

    public SharedDocumentProcessingTests(DocumentsFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;

        var services = new ServiceCollection();
        _ = services.AddSqliteTestDatabaseServices();
        _database = services.BuildServiceProvider();

        using IServiceScope scope = _database.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = context.Organizations.Add(_organization);
        _ = context.SaveChanges();
    }

    public void Dispose()
    {
        _database.Dispose();
    }

    /// <summary>
    /// The document was read before under another prompt, so each run replaces its overviews. The
    /// second run reads the overviews and vectors the first saved: it repeats no model call when
    /// its prompt is the same, and replaces what the first saved, not what was there before, when
    /// its prompt differs.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoRunsThatReadTheSameDocument_BothSaveTheirPass_AndEachPageKeepsOneOverviewAndOneVector(bool samePrompt)
    {
        string documentId = await StoreProcessedDocumentAsync(_earlierPrompts);
        using IServiceScope firstRun = _database.CreateScope();
        using IServiceScope secondRun = _database.CreateScope();
        DocumentInfo firstDocument = await ReadAsync(firstRun, documentId);
        DocumentInfo secondDocument = await ReadAsync(secondRun, documentId);
        ScriptedChatConnector firstModel = ModelAnsweringOverviews();
        ScriptedChatConnector secondModel = ModelAnsweringOverviews();

        await ProcessAsync(firstRun, firstDocument, firstModel, _runPrompts);
        await ProcessAsync(secondRun, secondDocument, secondModel, samePrompt ? _runPrompts : _otherRunPrompts);

        StoredDocument stored = await ReadStoredAsync(documentId);
        Assert.Equal(_pageTexts.Length, firstModel.Calls.Count);
        Assert.Equal(samePrompt ? 0 : _pageTexts.Length, secondModel.Calls.Count);
        AssertOnePageEach(stored);
        Assert.Equal(samePrompt ? firstDocument.Document!.OverviewPromptHash : secondDocument.Document!.OverviewPromptHash, stored.OverviewPromptHash);
    }

    /// <summary>
    /// Neither run found pages: the second run takes the pages the first stored rather than adding
    /// its own.
    /// </summary>
    [Fact]
    public async Task TwoRunsThatReadTheSameNewDocument_StoreItsPagesOnce()
    {
        string documentId = await StoreNewDocumentAsync();
        using IServiceScope firstRun = _database.CreateScope();
        using IServiceScope secondRun = _database.CreateScope();
        DocumentInfo firstDocument = await ReadAsync(firstRun, documentId);
        DocumentInfo secondDocument = await ReadAsync(secondRun, documentId);
        ScriptedChatConnector secondModel = ModelAnsweringOverviews();

        await ProcessAsync(firstRun, firstDocument, ModelAnsweringOverviews(), _runPrompts);
        await ProcessAsync(secondRun, secondDocument, secondModel, _runPrompts);

        AssertOnePageEach(await ReadStoredAsync(documentId));
        Assert.Empty(secondModel.Calls);
        Assert.Equal(_pageTexts.Length, secondDocument.Document!.Pages.Count);
    }

    /// <summary>
    /// The first run holds the document while the model reads its pages. The second run's claim on
    /// it waits until the first run has saved its pass, and then the second run holds the pages,
    /// overviews and vectors the first run saved. A claim on another document does not wait.
    /// </summary>
    [Fact]
    public async Task ARunsClaimOnTheDocument_WaitsWhileAnotherRunProcessesIt_ThenHoldsThePassThatRunSaved()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string documentId = await StoreNewDocumentAsync();
        string otherDocumentId = await StoreNewDocumentAsync();
        using IServiceScope firstRun = _database.CreateScope();
        using IServiceScope secondRun = _database.CreateScope();
        DocumentInfo firstDocument = await ReadAsync(firstRun, documentId);
        DocumentInfo secondDocument = await ReadAsync(secondRun, documentId);
        DocumentInfo otherDocument = await ReadAsync(secondRun, otherDocumentId);
        IDocumentRepository secondRunDocuments = DocumentRepositoryOf(secondRun);
        var firstRunReading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRunMayGoOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstModel = new ScriptedChatConnector(_ =>
        {
            firstRunReading.TrySetResult();
            firstRunMayGoOn.Task.Wait(cancellationToken);

            return ANSWER;
        });

        Task firstPass = ProcessAsync(firstRun, firstDocument, firstModel, _runPrompts);
        await firstRunReading.Task.WaitAsync(_signalLimit, cancellationToken);
        Task<IAsyncDisposable> secondClaim = secondRunDocuments.ClaimForProcessingAsync(secondDocument.Document!, cancellationToken);
        await (await secondRunDocuments.ClaimForProcessingAsync(otherDocument.Document!, cancellationToken).WaitAsync(_signalLimit, cancellationToken)).DisposeAsync();
        bool waitedForTheFirstRun = !secondClaim.IsCompleted;
        firstRunMayGoOn.SetResult();
        await firstPass.WaitAsync(_signalLimit, cancellationToken);
        await using IAsyncDisposable held = await secondClaim.WaitAsync(_signalLimit, cancellationToken);

        Assert.True(waitedForTheFirstRun);
        Assert.Equal([.. Enumerable.Range(1, _pageTexts.Length)], secondDocument.Document!.Pages.Select(page => page.PageNumber).Order());
        Assert.All(secondDocument.Document.Pages, page => Assert.Equal(OVERVIEW, page.Overview));
        Assert.All(secondDocument.Document.Pages, page => Assert.NotNull(page.EmbeddingVector));
        Assert.Equal(firstDocument.Document!.OverviewPromptHash, secondDocument.Document.OverviewPromptHash);
    }

    /// <summary>A run cancelled while it waits for the document gives up its place: the next run still gets the document once the holder lets go.</summary>
    [Fact]
    public async Task ARunCancelledWhileItWaitsForTheDocument_LeavesItToTheNextRun()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string documentId = await StoreNewDocumentAsync();
        using IServiceScope firstRun = _database.CreateScope();
        using IServiceScope cancelledRun = _database.CreateScope();
        using IServiceScope nextRun = _database.CreateScope();
        Document firstDocument = (await ReadAsync(firstRun, documentId)).Document!;
        Document cancelledDocument = (await ReadAsync(cancelledRun, documentId)).Document!;
        Document nextDocument = (await ReadAsync(nextRun, documentId)).Document!;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        IAsyncDisposable firstClaim = await DocumentRepositoryOf(firstRun).ClaimForProcessingAsync(firstDocument, cancellationToken);
        Task<IAsyncDisposable> cancelledClaim = DocumentRepositoryOf(cancelledRun).ClaimForProcessingAsync(cancelledDocument, cancel.Token);
        Task<IAsyncDisposable> nextClaim = DocumentRepositoryOf(nextRun).ClaimForProcessingAsync(nextDocument, cancellationToken);
        await cancel.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledClaim.WaitAsync(_signalLimit, cancellationToken));
        bool nextWaited = !nextClaim.IsCompleted;
        await firstClaim.DisposeAsync();
        await using IAsyncDisposable held = await nextClaim.WaitAsync(_signalLimit, cancellationToken);

        Assert.True(nextWaited);
    }

    private static IDocumentRepository DocumentRepositoryOf(IServiceScope run)
    {
        return run.ServiceProvider.GetRequiredService<IUserDataUnitOfWork>().Documents;
    }

    private static void AssertOnePageEach(StoredDocument stored)
    {
        Assert.Equal([.. Enumerable.Range(1, _pageTexts.Length)], stored.PageNumbers);
        Assert.All(stored.Overviews, overview => Assert.Equal(OVERVIEW, overview));
        Assert.Equal(_pageTexts.Length, stored.VectorsOfPages);
        Assert.Equal(_pageTexts.Length, stored.VectorRows);
    }

    private static PageOverviewPrompts Prompts(string systemPrompt)
    {
        return new PageOverviewPrompts
        {
            Pages = new PageOverviewPrompt { SystemPrompt = systemPrompt, UserPrompt = "Summarise page {0}." },
        };
    }

    private static ScriptedChatConnector ModelAnsweringOverviews()
    {
        return ScriptedChatConnector.Answering(ANSWER);
    }

    private async Task<string> StoreNewDocumentAsync()
    {
        using IServiceScope scope = _database.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        var document = new Document(new FileMetadata(_organization.Id, FILE_NAME, _report), MediaType.ApplicationPdf);
        _ = context.Documents.Add(document);
        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return document.Id;
    }

    private async Task<string> StoreProcessedDocumentAsync(PageOverviewPrompts prompts)
    {
        string documentId = await StoreNewDocumentAsync();
        using IServiceScope scope = _database.CreateScope();
        await ProcessAsync(scope, await ReadAsync(scope, documentId), ModelAnsweringOverviews(), prompts);

        return documentId;
    }

    /// <summary>The document as a run reads it when it starts, with its pages and their vectors; the file's bytes as storage gives them.</summary>
    private static async Task<DocumentInfo> ReadAsync(IServiceScope run, string documentId)
    {
        IUserDataUnitOfWork unitOfWork = run.ServiceProvider.GetRequiredService<IUserDataUnitOfWork>();
        Document document = (await unitOfWork.Documents.GetByIdAsync(documentId, TestContext.Current.CancellationToken))!;

        return new DocumentInfo(document.Id) { Document = document };
    }

    private async Task ProcessAsync(IServiceScope run, DocumentInfo documentInfo, ScriptedChatConnector model, PageOverviewPrompts prompts)
    {
        documentInfo.Document!.FileMetadata!.LoadBytes(_report);

        await _fixture.CreateDocumentProcessing(_output, _database.GetRequiredService<IServiceScopeFactory>(), model).ProcessDocumentsAsync(
            [documentInfo],
            run.ServiceProvider.GetRequiredService<IUserDataUnitOfWork>(),
            new Workflow { Configuration = new WorkflowConfiguration { PageOverviews = prompts } },
            cancellationToken: TestContext.Current.CancellationToken);
    }

    private async Task<StoredDocument> ReadStoredAsync(string documentId)
    {
        using IServiceScope scope = _database.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        List<Page> pages = await context.Pages.AsNoTracking()
            .Where(page => page.DocumentId == documentId)
            .OrderBy(page => page.PageNumber)
            .ToListAsync(TestContext.Current.CancellationToken);
        string? hash = await context.Documents.AsNoTracking()
            .Where(document => document.Id == documentId)
            .Select(document => document.OverviewPromptHash)
            .SingleAsync(TestContext.Current.CancellationToken);

        return new StoredDocument(
            [.. pages.Select(page => page.PageNumber)],
            [.. pages.Select(page => page.Overview)],
            pages.Count(page => page.EmbeddingVectorId is not null),
            await context.EmbeddingVectors.CountAsync(TestContext.Current.CancellationToken),
            hash);
    }

    private sealed record StoredDocument(int[] PageNumbers, string?[] Overviews, int VectorsOfPages, int VectorRows, string? OverviewPromptHash);
}
