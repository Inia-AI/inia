namespace IniaAi.Core.Documents;

/// <summary>
/// A pass waited longer than <c>PlatformSettings:IniaAi:DocumentProcessingWaitMinutes</c> for another
/// run to finish processing a document they share, and stopped without processing it.
/// </summary>
public sealed class DocumentProcessingWaitExceededException(string fileName, TimeSpan limit)
    : Exception($"Another run was still processing the document {fileName} after {limit.TotalMinutes:0} minutes, so this pass stopped without it.")
{
    public string FileName { get; } = fileName;

    public TimeSpan Limit { get; } = limit;
}
