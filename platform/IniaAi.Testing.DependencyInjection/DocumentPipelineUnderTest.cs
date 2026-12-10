using IniaAi.AiConnection.Abstractions;
using IniaAi.AiConnection.Common;
using IniaAi.Application.Common.Services;
using IniaAi.Common.Interfaces.Services;
using IniaAi.Configuration;
using IniaAi.Configuration.Storage;
using IniaAi.Core.Services;
using IniaAi.FileFormats.Pdf;
using IniaAi.Services.Documents;
using IniaAi.Testing.DependencyInjection.Mocks;
using IniaAi.Testing.Documents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace IniaAi.Testing.DependencyInjection;

/// <summary>
/// The document processing pipeline as a test drives it: the file formats under test, the model
/// the test scripts for every model call, word-hash embeddings and in-memory file storage, over the
/// test's own database scopes. The token ledger records in memory: the pipeline writes usage
/// without awaiting it, so a ledger that wrote to the test's database would write after the test.
/// </summary>
public static class DocumentPipelineUnderTest
{
    public static DocumentProcessingService Create(
        PlatformSettings settings,
        ITestOutputHelper output,
        IServiceScopeFactory scopes,
        IChatConnector model,
        IEmbeddingsConnector? embeddings = null,
        ILogger<DocumentProcessingService>? logger = null,
        IPdfFormat? pdf = null,
        ITokenUsageService? tokenUsage = null,
        TimeProvider? clock = null)
    {
        IOptions<PlatformSettings> options = Options.Create(settings);
        IPdfFormat pdfFormat = pdf ?? FileFormatsUnderTest.Pdf;
        var tenantModels = new TenantModelFamilyResolver(options, TestsLogger.CreateLogger<TenantModelFamilyResolver>(output));
        var fileStorage = new FileStorageManager(
            new TestFileStorageResolver(new TestFileStorageService()),
            Options.Create(new FileStorageSettings()));

        return new DocumentProcessingService(
            options,
            logger ?? TestsLogger.CreateLogger<DocumentProcessingService>(output),
            new PdfExtractor(TestsLogger.CreateLogger<PdfExtractor>(output)),
            pdfFormat,
            FileFormatsUnderTest.Workbooks,
            FileFormatsUnderTest.WordPages,
            embeddings ?? new WordHashEmbeddingsConnector(),
            new DocumentAnalysisService(settings, TestsLogger.CreateLogger<DocumentAnalysisService>(output), model, tenantModels, scopes, fileStorage, pdfFormat),
            new ExcelSheetAnalysisService(model, TestsLogger.CreateLogger<ExcelSheetAnalysisService>(output), scopes, tenantModels),
            new OcrTranscriptionService(TestsLogger.CreateLogger<OcrTranscriptionService>(output), model, scopes, pdfFormat, options),
            fileStorage,
            tenantModels,
            tokenUsage ?? new TestTokenUsageService(),
            clock);
    }
}
