using System.Globalization;
using System.Text;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.Workflows.EditorAgent;

/// <summary>
/// A staged report's documents, through <see cref="RunDocumentStager"/>: an original is staged only
/// when the platform holds its text, so the report-text check knows everything the agent reads.
/// </summary>
public sealed class EditorAgentReportDocuments
{
    public const string NO_TEXT_TO_CHECK = "it has no stored text, so the platform cannot check what is copied from it";

    private const string SECTION_INTRO =
        "Each original sits beside its stored page text (`.pages.txt`, each page opened by a `=== <marker> page N ===` line, "
        + "the document's marker named in the manifest). Search the text with `wf.py grep {0} TEXT`, list the files with "
        + "`wf.py docs {0}`, and Read only the pages you need. An original without stored text is not staged.";

    private readonly RunDocumentStager _stager;
    private readonly RunDocumentRules _rules;

    public EditorAgentReportDocuments(RunDocumentStager stager, IOptions<EditorAgentSettings> settings)
    {
        _stager = stager;
        _rules = Rules((long)settings.Value.MaxReportDocumentMegabytes * RunDocumentFiles.BYTES_PER_MEGABYTE);
    }

    /// <summary>The editor agent's rules: text required, classes named by key.</summary>
    internal static RunDocumentRules Rules(long maxFileBytes)
    {
        return new RunDocumentRules(maxFileBytes, RequiresText: true, ClassDisplayNames: false, NO_TEXT_TO_CHECK);
    }

    /// <summary>
    /// The report with its documents staged beside its run. The report's own files were charged to
    /// the budget when they were built.
    /// </summary>
    public async Task<EditorAgentReportEvidence> AddAsync(
        string organizationId,
        EditorAgentReportEvidence evidence,
        RunDocumentBudget budget,
        CancellationToken cancellationToken)
    {
        RunDocumentFiles? files = await _stager.StageAsync(organizationId, evidence.Summary.Id, budget, _rules, cancellationToken);
        return files is null ? evidence : AddTo(files, evidence);
    }

    /// <summary>
    /// The report with its documents' text added for the report-text check, nothing staged: a
    /// report an earlier turn of the conversation staged.
    /// </summary>
    public async Task<EditorAgentReportEvidence> WithTextsAsync(
        string organizationId,
        EditorAgentReportEvidence evidence,
        CancellationToken cancellationToken)
    {
        List<string> texts = await _stager.TextsAsync(organizationId, evidence.Summary.Id, _rules.MaxFileBytes, cancellationToken);
        return evidence with { RunTexts = [.. evidence.RunTexts, .. texts] };
    }

    /// <summary>The report with these files after its run file and their section in its header.</summary>
    internal static EditorAgentReportEvidence AddTo(RunDocumentFiles files, EditorAgentReportEvidence evidence)
    {
        List<AgentRunDocument> documents = [.. evidence.Documents];
        if (documents.Count > 0)
        {
            string section = files.Section(string.Format(CultureInfo.InvariantCulture, SECTION_INTRO, evidence.Summary.Id));
            string header = Encoding.UTF8.GetString(documents[0].Content.Span).TrimEnd() + "\n\n" + section;
            documents[0] = documents[0] with { Content = Encoding.UTF8.GetBytes(header) };
        }

        return evidence with
        {
            Documents = [.. documents, .. files.Documents],
            RunTexts = [.. evidence.RunTexts, .. files.Texts],
        };
    }
}
