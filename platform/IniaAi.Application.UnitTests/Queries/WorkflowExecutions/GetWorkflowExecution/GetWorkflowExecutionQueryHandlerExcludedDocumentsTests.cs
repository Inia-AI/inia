using ErrorOr;
using IniaAi.Application.Common.CreditCosts;
using IniaAi.Application.Common.Services;
using IniaAi.Application.Common.Workflows;
using IniaAi.Application.Queries.WorkflowExecutions.GetWorkflowExecution;
using IniaAi.Common.Enums;
using IniaAi.Domain.Core.Interfaces;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Specifications.Documents;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.Infrastructure.Persistence.Core.Repositories;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing.DependencyInjection;
using IniaAi.WebApi.Contracts.Responses.WorkflowOutput;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text;

namespace IniaAi.Application.UnitTests.Queries.WorkflowExecutions.GetWorkflowExecution;

/// <summary>
/// The report poll against a real database: a document a stage took out of the run leaves the
/// input list and is shown in its own list with the reason, so a consumer can tell a document
/// that was never sent from one that was sent and dropped, and a refused run carries its kind and
/// detail on the same response. A document deleted after the run still comes by its name, marked
/// as deleted.
/// </summary>
public class GetWorkflowExecutionQueryHandlerExcludedDocumentsTests : IDisposable
{
    private const string ORG_ID = "org-test";
    private const string USER_ID = "user-test";
    private const string JOB_ID = "job-excluded-documents";
    private const string REASON = "NotExpectedDocument";
    private const string OUTPUT_CLASS = "spread";

    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _serviceProvider;
    private readonly UserDataDbContext _context;
    private readonly GetWorkflowExecutionQueryHandler _handler;

    public GetWorkflowExecutionQueryHandlerExcludedDocumentsTests()
    {
        var services = new ServiceCollection();
        _ = services.AddTestDatabaseServices();
        _ = services.AddScoped<ICoreWorkflowTypeRepository, CoreWorkflowTypeRepository>();

        _serviceProvider = services.BuildServiceProvider();
        _context = _serviceProvider.GetRequiredService<UserDataDbContext>();

        _handler = new GetWorkflowExecutionQueryHandler(
            NullLogger<GetWorkflowExecutionQueryHandler>.Instance,
            _serviceProvider.GetRequiredService<IUserDataUnitOfWork>(),
            _serviceProvider.GetRequiredService<ICoreUnitOfWork>(),
            new NoBaselineReader(),
            new NextWorkflows(_serviceProvider.GetRequiredService<ICoreUnitOfWork>(), _serviceProvider.GetRequiredService<WorkflowTypeAccess>(), new EveryWorkflowAvailable(), new NoCreditCost()),
            new SilentAgentRunActivityFeed());
    }

    [Fact]
    public async Task Handle_ListsADroppedDocumentApart_WithItsReason_AndNotAsInput()
    {
        WorkflowExecution execution = await SeedExecutionAsync();
        Document kept = await SeedDocumentInfoAsync("statement.pdf", excluded: false);
        Document dropped = await SeedDocumentInfoAsync("holiday-photo.pdf", excluded: true);

        WorkflowExecutionDto result = await HandleAsync(execution.Id);

        WorkflowExecutionDocumentDto input = Assert.Single(result.WorkflowExecutionDocuments!);
        Assert.Equal(kept.Id, input.FileId);
        Assert.Null(input.ExclusionReason);
        Assert.Null(input.ExcludedAt);

        WorkflowExecutionDocumentDto excluded = Assert.Single(result.ExcludedDocuments!);
        Assert.Equal(dropped.Id, excluded.FileId);
        Assert.Equal("holiday-photo", excluded.Name);
        Assert.Equal(REASON, excluded.ExclusionReason);
        Assert.NotNull(excluded.ExcludedAt);
    }

    [Fact]
    public async Task Handle_AnEarlierVersionOfAnOutputWorkbook_IsInNeitherList_AndTheCurrentOneNamesEveryVersion()
    {
        var workflow = new Workflow("Spread") { OrganizationId = ORG_ID };
        _ = new DocumentClass(workflow, OUTPUT_CLASS) { DisplayName = "Spread", IsOutputDocument = true };
        _ = await _context.Workflows.AddAsync(workflow, TestContext.Current.CancellationToken);
        WorkflowExecution execution = await SeedExecutionAsync(workflowId: workflow.Id);
        Document first = await SeedDocumentInfoAsync("spread.xlsx", excluded: false, OUTPUT_CLASS, MediaType.ApplicationVndOpenXmlFormatsOfficeDocumentSpreadsheetMlSheet, DocumentInfo.REPLACED_BY_EDIT);
        Document current = await SeedDocumentInfoAsync("spread.xlsx", excluded: false, OUTPUT_CLASS, MediaType.ApplicationVndOpenXmlFormatsOfficeDocumentSpreadsheetMlSheet);
        _ = await _context.ReportFileRevisions.AddAsync(
            new ReportFileRevision
            {
                OrganizationId = ORG_ID,
                WorkflowExecutionId = execution.Id,
                DocumentClass = OUTPUT_CLASS,
                FirstDocumentId = first.Id,
                Version = 2,
                ReplacedDocumentId = first.Id,
                ReplacementDocumentId = current.Id,
                Origin = ReportFileRevisionOrigin.Accept,
                UserId = USER_ID,
            },
            TestContext.Current.CancellationToken);
        _ = await _context.SaveChangesAsync(TestContext.Current.CancellationToken);
        _context.ChangeTracker.Clear();

        WorkflowExecutionDto result = await HandleAsync(execution.Id);

        WorkflowExecutionDocumentDto shown = Assert.Single(result.WorkflowExecutionDocuments!);
        Assert.Equal((current.Id, (int?)2), (shown.FileId, shown.WorkbookVersion));
        Assert.Equal([(1, first.Id), (2, current.Id)], shown.WorkbookVersions!.Select(static version => (version.Number, version.FileId)));
        Assert.Empty(result.ExcludedDocuments!);
    }

    [Fact]
    public async Task Handle_ARefusedRun_CarriesItsKindAndDetail_BesideTheDocumentItDropped()
    {
        const string DETAIL = "Missing document: Custody statement. The report cannot run without it, and none of the documents you sent is one.";
        WorkflowExecution execution = await SeedExecutionAsync(failureKind: "RejectedAtIntake", failureDetail: DETAIL);
        Document dropped = await SeedDocumentInfoAsync("holiday-photo.pdf", excluded: true);

        WorkflowExecutionDto result = await HandleAsync(execution.Id);

        Assert.Equal(WebApi.Contracts.Enums.WorkflowState.Failed, result.WorkflowState);
        Assert.Equal("RejectedAtIntake", result.FailureKind);
        Assert.Equal(DETAIL, result.FailureDetail);
        Assert.Equal(dropped.Id, Assert.Single(result.ExcludedDocuments!).FileId);
    }

    [Fact]
    public async Task Handle_WhenNothingWasDropped_ReturnsAnEmptyExcludedList()
    {
        WorkflowExecution execution = await SeedExecutionAsync();
        _ = await SeedDocumentInfoAsync("statement.pdf", excluded: false);

        WorkflowExecutionDto result = await HandleAsync(execution.Id);

        _ = Assert.Single(result.WorkflowExecutionDocuments!);
        Assert.Empty(result.ExcludedDocuments!);
    }

    [Fact]
    public async Task Handle_AnExecutionWithNoWorkflowType_IsNotFound_WithNoPlaceholderLeftInItsText()
    {
        var execution = new WorkflowExecution { OrganizationId = ORG_ID, JobId = JOB_ID };
        _ = await _context.WorkflowExecutions.AddAsync(execution, TestContext.Current.CancellationToken);
        _ = await _context.SaveChangesAsync(TestContext.Current.CancellationToken);
        _context.ChangeTracker.Clear();

        ErrorOr<WorkflowExecutionDto> result = await _handler.Handle(
            new GetWorkflowExecutionQuery(ORG_ID, USER_ID, execution.Id),
            TestContext.Current.CancellationToken);

        Assert.Equal(ErrorType.NotFound, result.FirstError.Type);
        Assert.DoesNotContain("{", result.FirstError.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Handle_AfterItsDocumentIsDeleted_TheFinishedReportLoadsAndNamesTheDocumentAsDeleted()
    {
        WorkflowExecution execution = await SeedExecutionAsync();
        Document kept = await SeedDocumentInfoAsync("statement.pdf", excluded: false);
        Document deleted = await SeedDocumentInfoAsync("annual-report.pdf", excluded: false);
        IUserDataUnitOfWork unitOfWork = _serviceProvider.GetRequiredService<IUserDataUnitOfWork>();
        unitOfWork.Documents.Remove((await unitOfWork.Documents.GetFirstOrDefaultAsync(new DocumentByIdTrackingSpec(deleted.Id), TestContext.Current.CancellationToken))!);
        _ = await unitOfWork.CompleteAsync(TestContext.Current.CancellationToken);
        _context.ChangeTracker.Clear();

        WorkflowExecutionDto result = await HandleAsync(execution.Id);

        Assert.Equal(2, result.WorkflowExecutionDocuments!.Count);
        WorkflowExecutionDocumentDto gone = result.WorkflowExecutionDocuments.Single(document => document.FileId == deleted.Id);
        Assert.True(gone.IsDeleted);
        Assert.Equal("annual-report", gone.Name);
        Assert.Equal(".pdf", gone.Extension);
        Assert.False(result.WorkflowExecutionDocuments.Single(document => document.FileId == kept.Id).IsDeleted);
    }

    private async Task<WorkflowExecutionDto> HandleAsync(string executionId)
    {
        ErrorOr<WorkflowExecutionDto> result = await _handler.Handle(
            new GetWorkflowExecutionQuery(ORG_ID, USER_ID, executionId),
            TestContext.Current.CancellationToken);

        Assert.False(result.IsError);
        return result.Value;
    }

    private async Task<WorkflowExecution> SeedExecutionAsync(string? failureKind = null, string? failureDetail = null, string? workflowId = null)
    {
        var execution = new WorkflowExecution
        {
            OrganizationId = ORG_ID,
            WorkflowTypeId = "workflow-type-1",
            JobId = JOB_ID,
            WorkflowId = workflowId,
        };

        if (failureKind is not null)
        {
            execution.WorkflowState = WorkflowState.Failed;
            execution.FailureKind = failureKind;
            execution.FailureDetail = failureDetail;
        }

        _ = await _context.WorkflowExecutions.AddAsync(execution, TestContext.Current.CancellationToken);
        _ = await _context.SaveChangesAsync(TestContext.Current.CancellationToken);
        _context.ChangeTracker.Clear();

        return execution;
    }

    private async Task<Document> SeedDocumentInfoAsync(
        string fileName,
        bool excluded,
        string documentClass = "",
        MediaType mediaType = MediaType.ApplicationPdf,
        string? replacedBy = null)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(fileName);
        var fileMetadata = new FileMetadata(ORG_ID, fileName, bytes);
        var document = new Document(fileMetadata, mediaType) { OrganizationId = ORG_ID };
        var documentInfo = new DocumentInfo(document.Id) { Document = document, JobId = JOB_ID, DocumentClass = documentClass };

        if (excluded)
        {
            documentInfo.ExcludeFromRun(REASON, DateTime.UtcNow);
        }

        if (replacedBy is not null)
        {
            documentInfo.ExcludeFromRun(replacedBy, DateTime.UtcNow);
        }

        _ = await _context.Set<DocumentInfo>().AddAsync(documentInfo, TestContext.Current.CancellationToken);
        _ = await _context.SaveChangesAsync(TestContext.Current.CancellationToken);
        _context.ChangeTracker.Clear();

        return document;
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
        GC.SuppressFinalize(this);
    }
}
