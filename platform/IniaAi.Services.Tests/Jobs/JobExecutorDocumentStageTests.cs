using IniaAi.Common.Enums;
using IniaAi.Core.Documents;
using IniaAi.Core.Workflows.Outputs;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Entities.Workflows.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Services.Documents;
using IniaAi.Services.Jobs;
using IniaAi.Services.Models.Jobs;
using IniaAi.Services.Tests.Documents;
using IniaAi.Testing;
using IniaAi.Testing.DependencyInjection;
using IniaAi.Testing.DependencyInjection.Mocks;
using IniaAi.Testing.Documents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IniaAi.Services.Tests.Jobs;

/// <summary>
/// A run whose documents could not be processed, against EF Core's in-memory store: the execution
/// fails as documents not processed, with a detail that names the file, says what happened and
/// what to do next, so the app shows why the run stopped. A run cancelled while it processes its
/// documents stays cancelled.
/// </summary>
public sealed class JobExecutorDocumentStageTests : IClassFixture<DocumentsFixture>, IDisposable
{
    private const string ORGANIZATION_ID = "org-document-stage";
    private const string WORKFLOW_TYPE_ID = "DocumentStageType";
    private const string EXECUTION_ID = "execution-document-stage";
    private const string FILE_NAME = "statement.pdf";
    private const string STOPPED = "The report stopped before its blocks because";
    private const string TRY_AGAIN = "Start the report again, and if it stops again, contact support.";
    private const string MODEL_TIMEOUT = "The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing.";
    private const string PAGE_TEXT = "The group's revenue rose by twelve percent, and its operating margin held at nine percent across the year.";

    private static readonly TimeSpan _signalLimit = TimeSpan.FromSeconds(30);

    private readonly DocumentsFixture _fixture;
    private readonly ITestOutputHelper _output;
    private readonly Microsoft.Extensions.DependencyInjection.ServiceProvider _provider;

    public JobExecutorDocumentStageTests(DocumentsFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;

        var services = new ServiceCollection();
        _ = services.AddTestDatabaseServices();
        _provider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
    }

    /// <summary>The file opens only with a password. The failure keeps the row that names the document among the run's failed steps.</summary>
    [Fact]
    public async Task ARunWhoseDocumentNeedsAPassword_FailsAsDocumentsNotProcessed_AndSaysToUploadItWithItsPassword()
    {
        byte[] locked = PdfFixtures.Encrypted(PdfFixtures.Plain(PAGE_TEXT), userPassword: "user-pw", ownerPassword: "owner-pw");
        Job job = await StartedJobAsync(prompts: null);

        Exception failure = await RunDocumentStageAsync(job, Document(locked), ProcessingWith(ScriptedChatConnector.Answering("<answer>An overview.</answer>")));
        WorkflowExecution execution = await FailedExecutionAsync(job, failure);

        Assert.Equal(WorkflowExecutionFailureKinds.DOCUMENTS_NOT_PROCESSED, execution.FailureKind);
        Assert.Equal(
            $"{STOPPED} the document {FILE_NAME} could not be opened without a password. Upload it again with its password, then start the report again.",
            execution.FailureDetail);
        WorkflowExecutionLog intakeRow = await ReadAsync(context => context.WorkflowExecutionLogs.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));
        Assert.Contains("password-protected", intakeRow.Error);
    }

    /// <summary>
    /// The model call timed out while the job ran on: the timeout is a failure of the run, not a
    /// cancellation, and the detail keeps the timeout's own text out of the reader's sight.
    /// </summary>
    [Fact]
    public async Task ARunWhoseModelCallTimesOut_FailsAsDocumentsNotProcessed_InTheReadersTerms()
    {
        Job job = await StartedJobAsync(PageOverviewPromptsWith("Summarise page {0}."));
        var timingOut = new ScriptedChatConnector(_ => throw new TaskCanceledException(MODEL_TIMEOUT, new TimeoutException()));

        Exception failure = await RunDocumentStageAsync(job, Document(PdfFixtures.Plain(PAGE_TEXT)), ProcessingWith(timingOut));
        WorkflowExecution execution = await FailedExecutionAsync(job, failure);

        Assert.IsType<TaskCanceledException>(failure.InnerException);
        Assert.Equal(WorkflowExecutionFailureKinds.DOCUMENTS_NOT_PROCESSED, execution.FailureKind);
        Assert.Equal(
            $"{STOPPED} the platform could not read the document {FILE_NAME}. This is a problem on our side, not with the document. {TRY_AGAIN}",
            execution.FailureDetail);
    }

    /// <summary>Another run holds the document past the wait limit, on a clock the test moves.</summary>
    [Fact]
    public async Task ARunThatWaitsPastTheLimitForAnotherRunsDocument_FailsAsDocumentsNotProcessed_AndSaysSo()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Job job = await StartedJobAsync(prompts: null);
        Document document = Document(PdfFixtures.Plain(PAGE_TEXT));
        var clock = new SignallingClock(new ManualClock(DateTimeOffset.UnixEpoch));
        using IServiceScope otherRun = _provider.CreateScope();
        await using IAsyncDisposable otherRunsClaim = await otherRun.ServiceProvider.GetRequiredService<IUserDataUnitOfWork>().Documents
            .ClaimForProcessingAsync(document, cancellationToken);

        Task<Exception> waiting = RunDocumentStageAsync(job, document, ProcessingWith(ScriptedChatConnector.Answering("<answer>An overview.</answer>"), clock));
        await clock.TimerMade.Task.WaitAsync(_signalLimit, cancellationToken);
        clock.Advance(TimeSpan.FromMinutes(_fixture.PlatformSettings.IniaAi.DocumentProcessingWaitMinutes + 1));
        WorkflowExecution execution = await FailedExecutionAsync(job, await waiting.WaitAsync(_signalLimit, cancellationToken));

        Assert.Equal(WorkflowExecutionFailureKinds.DOCUMENTS_NOT_PROCESSED, execution.FailureKind);
        Assert.Equal(
            $"{STOPPED} another report was still reading the document {FILE_NAME} after {_fixture.PlatformSettings.IniaAi.DocumentProcessingWaitMinutes} minutes. {TRY_AGAIN}",
            execution.FailureDetail);
    }

    [Fact]
    public async Task ARunCancelledWhileItProcessesItsDocuments_StaysCancelled()
    {
        Job job = await StartedJobAsync(prompts: null);
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateExecutor(ProcessingWith(ScriptedChatConnector.Answering("<answer>An overview.</answer>")))
            .ProcessRunDocumentsAsync(job, [Info(Document(PdfFixtures.Plain(PAGE_TEXT)))], UnitOfWork, [], cancel.Token));
    }

    private IUserDataUnitOfWork UnitOfWork => _provider.GetRequiredService<IUserDataUnitOfWork>();

    private static Document Document(byte[] bytes)
    {
        return new Document(new FileMetadata(ORGANIZATION_ID, FILE_NAME, bytes), MediaType.ApplicationPdf);
    }

    private static DocumentInfo Info(Document document)
    {
        return new DocumentInfo(document.Id) { Document = document };
    }

    private static PageOverviewPrompts PageOverviewPromptsWith(string userPrompt)
    {
        return new PageOverviewPrompts { Pages = new PageOverviewPrompt { SystemPrompt = "You summarise pages.", UserPrompt = userPrompt } };
    }

    private async Task<Job> StartedJobAsync(PageOverviewPrompts? prompts)
    {
        var job = new Job(ORGANIZATION_ID, WORKFLOW_TYPE_ID)
        {
            Workflow = new Workflow { WorkflowTypeId = WORKFLOW_TYPE_ID, Configuration = new WorkflowConfiguration { PageOverviews = prompts } },
            WorkflowExecutionId = EXECUTION_ID,
        };
        UserDataDbContext context = _provider.GetRequiredService<UserDataDbContext>();
        _ = await context.WorkflowExecutions.AddAsync(
            new WorkflowExecution { Id = EXECUTION_ID, OrganizationId = ORGANIZATION_ID, WorkflowState = WorkflowState.ProcessingDocuments },
            TestContext.Current.CancellationToken);
        _ = await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return job;
    }

    private DocumentProcessingService ProcessingWith(ScriptedChatConnector model, TimeProvider? clock = null)
    {
        return _fixture.CreateDocumentProcessing(_output, _provider.GetRequiredService<IServiceScopeFactory>(), model, clock: clock);
    }

    private async Task<Exception> RunDocumentStageAsync(Job job, Document document, DocumentProcessingService processing)
    {
        return await Assert.ThrowsAnyAsync<Exception>(() => CreateExecutor(processing)
            .ProcessRunDocumentsAsync(job, [Info(document)], UnitOfWork, [], TestContext.Current.CancellationToken));
    }

    private async Task<WorkflowExecution> FailedExecutionAsync(Job job, Exception failure)
    {
        await CreateExecutor(processing: null!).HandleJobError(job, failure);
        WorkflowExecution execution = await ReadAsync(context => context.WorkflowExecutions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));
        Assert.Equal(WorkflowState.Failed, execution.WorkflowState);

        return execution;
    }

    private async Task<T> ReadAsync<T>(Func<UserDataDbContext, Task<T>> read)
    {
        using IServiceScope scope = _provider.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<UserDataDbContext>());
    }

    private JobExecutor CreateExecutor(DocumentProcessingService processing)
    {
        IServiceScopeFactory scopes = _provider.GetRequiredService<IServiceScopeFactory>();

        return new JobExecutor(
            NullLogger<JobExecutor>.Instance,
            scopes,
            processing,
            workflowOutputService: new WorkflowOutputService(
                _fixture.GetWorkflowOutputBuilder(),
                DocumentsFixture.GetWorkflowOutputValidator(),
                scopes,
                NullLogger<WorkflowOutputService>.Instance),
            emailIntakeJobStage: null!,
            runInputStage: new PassThroughRunInputStage(),
            runContentCheck: new PassRunContentCheck());
    }

    /// <summary>A clock the test moves, which says when the code under test has set a timer on it, so the test moves it only then.</summary>
    private sealed class SignallingClock(ManualClock clock) : TimeProvider
    {
        public TaskCompletionSource TimerMade { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override DateTimeOffset GetUtcNow()
        {
            return clock.GetUtcNow();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = clock.CreateTimer(callback, state, dueTime, period);
            _ = TimerMade.TrySetResult();

            return timer;
        }

        public void Advance(TimeSpan by)
        {
            clock.Advance(by);
        }
    }
}
