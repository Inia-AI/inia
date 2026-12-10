using IniaAi.Common.Enums;
using IniaAi.Configuration;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.Infrastructure.Persistence.Core.Contexts;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing;
using IniaAi.Testing.DependencyInjection;
using IniaAi.Testing.DependencyInjection.Mocks;
using IniaAi.Testing.Documents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServiceProvider = Microsoft.Extensions.DependencyInjection.ServiceProvider;

namespace IniaAi.WebApi.IntegrationTests.Persistence;

/// <summary>
/// Runs sent the same file share one stored document. On PostgreSQL, which keeps a time to the
/// microsecond, and on SQL Server: a second run that read the document before the first saved its
/// pass goes on from that pass, and a unit of work that processes a document it already processed
/// itself keeps the pages it holds. Each page keeps one overview and one vector.
/// </summary>
public sealed class SharedDocumentProcessingOnBothProvidersTests(ITestOutputHelper output)
{
    private const string TEST_DB_PREFIX = "iniaai_shareddoc_";
    private const string GUARD_NAME = "processing a shared document";
    private const string FILE_NAME = "annual-report.pdf";
    private const string OVERVIEW = "An overview of the page.";
    private const string ANSWER = $"<answer>{OVERVIEW}</answer>";

    private static readonly string[] _pageTexts =
    [
        "The group's revenue rose by twelve percent, and its operating margin held at nine percent across the year.",
        "Net debt fell to two point one billion as the group repaid the bonds that fell due in the spring.",
        "The board proposes a final dividend of forty cents a share, payable to holders on the register in June.",
    ];

    private static readonly PageOverviewPrompts _earlierPrompts = Prompts("You summarise pages for an earlier workflow.");
    private static readonly PageOverviewPrompts _runPrompts = Prompts("You summarise pages of an annual report.");
    private static readonly PageOverviewPrompts _otherRunPrompts = Prompts("You summarise pages for a credit review.");

    private static readonly DateTimeOffset _finerThanAMicrosecond = new DateTimeOffset(2026, 12, 7, 15, 0, 0, TimeSpan.Zero).AddTicks(1_234_567);

    private readonly byte[] _report = PdfFixtures.Pages(_pageTexts);

    [Theory]
    [InlineData(BothProvidersUserDataDatabase.MSSQL, true)]
    [InlineData(BothProvidersUserDataDatabase.MSSQL, false)]
    [InlineData(BothProvidersUserDataDatabase.POSTGRESQL, true)]
    [InlineData(BothProvidersUserDataDatabase.POSTGRESQL, false)]
    public async Task TwoRunsThatReadTheSameDocument_BothSaveTheirPass_AndEachPageKeepsOneOverviewAndOneVector(string provider, bool samePrompt)
    {
        await WithDatabaseAsync(provider, async services =>
        {
            string documentId = await StoreDocumentAsync(services);
            await ProcessAsync(services, documentId, ModelAnsweringOverviews(), _earlierPrompts);
            using IServiceScope firstRun = services.CreateScope();
            using IServiceScope secondRun = services.CreateScope();
            DocumentInfo firstDocument = await ReadAsync(firstRun, documentId);
            DocumentInfo secondDocument = await ReadAsync(secondRun, documentId);
            ScriptedChatConnector firstModel = ModelAnsweringOverviews();
            ScriptedChatConnector secondModel = ModelAnsweringOverviews();

            await ProcessAsync(services, firstRun, [firstDocument], firstModel, _runPrompts);
            await ProcessAsync(services, secondRun, [secondDocument], secondModel, samePrompt ? _runPrompts : _otherRunPrompts);

            Assert.Equal(_pageTexts.Length, firstModel.Calls.Count);
            Assert.Equal(samePrompt ? 0 : _pageTexts.Length, secondModel.Calls.Count);
            await AssertOnePageEachAsync(services, documentId);
        });
    }

    /// <summary>
    /// The unit of work saved the document's pass itself, then is given the document again, twice
    /// in one list, as the editor's unit of work is on its next run. It holds the pages it already
    /// has: none is detached and read again, and no model is called again. The pass is stamped at
    /// a time finer than a microsecond, as a Linux host's clock gives it, which PostgreSQL stores
    /// to the microsecond.
    /// </summary>
    [Theory]
    [InlineData(BothProvidersUserDataDatabase.MSSQL)]
    [InlineData(BothProvidersUserDataDatabase.POSTGRESQL)]
    public async Task AUnitOfWorkGivenADocumentItProcessedItself_KeepsThePagesItHolds(string provider)
    {
        await WithDatabaseAsync(provider, async services =>
        {
            string documentId = await StoreDocumentAsync(services);
            using IServiceScope run = services.CreateScope();
            DocumentInfo document = await ReadAsync(run, documentId);
            ScriptedChatConnector model = ModelAnsweringOverviews();
            var clock = new ManualClock(_finerThanAMicrosecond);
            await ProcessAsync(services, run, [document], model, _runPrompts, clock);
            List<Page> pagesHeld = [.. document.Document!.Pages];

            await ProcessAsync(services, run, [document, new DocumentInfo(documentId) { Document = document.Document }], model, _runPrompts, clock);

            UserDataDbContext context = run.ServiceProvider.GetRequiredService<UserDataDbContext>();
            Assert.Equal(_pageTexts.Length, model.Calls.Count);
            Assert.Equal(pagesHeld.Count, document.Document.Pages.Count);
            Assert.All(pagesHeld, page => Assert.Contains(page, document.Document.Pages));
            Assert.All(pagesHeld, page => Assert.NotEqual(EntityState.Detached, context.Entry(page).State));
            await AssertOnePageEachAsync(services, documentId);
        });
    }

    private async Task WithDatabaseAsync(string provider, Func<ServiceProvider, Task> test)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DbContextOptions<UserDataDbContext> options = await BothProvidersUserDataDatabase.OptionsOrSkipAsync(provider, TEST_DB_PREFIX, GUARD_NAME, cancellationToken);
        try
        {
            await using (UserDataDbContext setup = new(options))
            {
                await setup.Database.MigrateAsync(cancellationToken);
            }

            string coreDatabase = $"{TEST_DB_PREFIX}core-{Guid.NewGuid():N}";
            await using ServiceProvider services = BothProvidersHandlers.BuildServices(
                options,
                configure: added => added.AddDbContext<CoreDbContext>(core => core.UseInMemoryDatabase(coreDatabase)));
            await test(services);
        }
        finally
        {
            await using UserDataDbContext cleanup = new(options);
            _ = await cleanup.Database.EnsureDeletedAsync(cancellationToken);
        }
    }

    private async Task<string> StoreDocumentAsync(ServiceProvider services)
    {
        using IServiceScope scope = services.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        var organization = new Organization("Shared document owner");
        var document = new Document(new FileMetadata(organization.Id, FILE_NAME, _report), MediaType.ApplicationPdf);
        _ = context.Organizations.Add(organization);
        _ = context.Documents.Add(document);
        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return document.Id;
    }

    /// <summary>The document as a run reads it when it starts, with its pages and their vectors.</summary>
    private static async Task<DocumentInfo> ReadAsync(IServiceScope run, string documentId)
    {
        IUserDataUnitOfWork unitOfWork = run.ServiceProvider.GetRequiredService<IUserDataUnitOfWork>();
        Document document = (await unitOfWork.Documents.GetByIdAsync(documentId, TestContext.Current.CancellationToken))!;

        return new DocumentInfo(document.Id) { Document = document };
    }

    private async Task ProcessAsync(ServiceProvider services, string documentId, ScriptedChatConnector model, PageOverviewPrompts prompts)
    {
        using IServiceScope run = services.CreateScope();
        await ProcessAsync(services, run, [await ReadAsync(run, documentId)], model, prompts);
    }

    /// <summary>One run's pass over its documents; the file's bytes as storage gives them.</summary>
    private async Task ProcessAsync(
        ServiceProvider services,
        IServiceScope run,
        List<DocumentInfo> documentInfos,
        ScriptedChatConnector model,
        PageOverviewPrompts prompts,
        TimeProvider? clock = null)
    {
        foreach (DocumentInfo documentInfo in documentInfos)
        {
            documentInfo.Document!.FileMetadata!.LoadBytes(_report);
        }

        await DocumentPipelineUnderTest.Create(new PlatformSettings(), output, services.GetRequiredService<IServiceScopeFactory>(), model, clock: clock)
            .ProcessDocumentsAsync(
                documentInfos,
                run.ServiceProvider.GetRequiredService<IUserDataUnitOfWork>(),
                new Workflow { Configuration = new WorkflowConfiguration { PageOverviews = prompts } },
                cancellationToken: TestContext.Current.CancellationToken);
    }

    private static async Task AssertOnePageEachAsync(ServiceProvider services, string documentId)
    {
        using IServiceScope scope = services.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        List<Page> pages = await context.Pages.AsNoTracking()
            .Where(page => page.DocumentId == documentId)
            .OrderBy(page => page.PageNumber)
            .ToListAsync(TestContext.Current.CancellationToken);
        int vectorRows = await context.EmbeddingVectors.CountAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Enumerable.Range(1, _pageTexts.Length), pages.Select(page => page.PageNumber));
        Assert.All(pages, page => Assert.Equal(OVERVIEW, page.Overview));
        Assert.All(pages, page => Assert.NotNull(page.EmbeddingVectorId));
        Assert.Equal(_pageTexts.Length, vectorRows);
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
}
