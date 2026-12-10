using IniaAi.Core.Workflows;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.FileFormats.Unlock;

namespace IniaAi.Core.Documents;

/// <summary>
/// The run's documents could not be processed, so the run stopped before its blocks. The detail is
/// written for the reader of the report: it names the files, says what happened and what to do next.
/// The error that stopped the processing stays the inner exception, for the logs.
/// </summary>
public sealed class DocumentsNotProcessedException(IReadOnlyList<string> fileNames, Exception cause)
    : Exception(DetailFor(fileNames, cause), cause), IWorkflowExecutionFailure
{
    private const string STOPPED = "The report stopped before its blocks because";
    private const string TRY_AGAIN = "Start the report again, and if it stops again, contact support.";

    public string FailureKind => WorkflowExecutionFailureKinds.DOCUMENTS_NOT_PROCESSED;

    public string FailureDetail => Message;

    /// <summary>
    /// Whether an error in the document stage becomes this failure. An error after the job was
    /// cancelled stays the cancellation; a model or web call that timed out while the job ran on is
    /// a failure. A failure that already has its kind keeps it, and a fenced run stays fenced,
    /// since it must write nothing.
    /// </summary>
    public static bool Classifies(Exception exception, CancellationToken jobCancellation)
    {
        return !(exception is OperationCanceledException && jobCancellation.IsCancellationRequested)
            && exception is not (IWorkflowExecutionFailure or WorkflowExecutionFencedException);
    }

    private static string DetailFor(IReadOnlyList<string> fileNames, Exception cause)
    {
        string documents = fileNames.Count == 1
            ? $"the document {fileNames[0]}"
            : $"the documents {string.Join(", ", fileNames)}";

        return cause switch
        {
            DocumentPasswordProtectedException =>
                $"{STOPPED} {documents} could not be opened without a password. Upload it again with its password, then start the report again.",
            DocumentProcessingWaitExceededException waited =>
                $"{STOPPED} another report was still reading {documents} after {waited.Limit.TotalMinutes:0} minutes. {TRY_AGAIN}",
            _ =>
                $"{STOPPED} the platform could not read {documents}. This is a problem on our side, not with the document. {TRY_AGAIN}",
        };
    }
}
