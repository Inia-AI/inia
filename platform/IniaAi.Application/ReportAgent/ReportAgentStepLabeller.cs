using System.Globalization;
using System.Text.RegularExpressions;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Common.Interfaces.Services.AgentRuntime.Activity;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Names Inia's steps in plain words from the files a report turn stages: "Reading FOCUS Part
/// II.pdf, page 14", "Searching FOCUS Part II.pdf", "Reading the report". A step never shows a
/// command, a path or an id, and Inia's remarks between steps are not shown: the answer is.
/// </summary>
public sealed partial class ReportAgentStepLabeller : IAgentActivityStepLabeller
{
    public const string READING = "Reading {0}";
    public const string READING_PAGE = "Reading {0}, page {1}";
    public const string SEARCHING = "Searching {0}";
    public const string SEARCHING_DOCUMENTS = "Searching the documents";
    public const string READING_REPORT = "Reading the report";
    public const string READING_DATA = "Reading the report's data";
    public const string READING_SEARCH = "Reading the stored web search answers";
    public const string READING_DOCUMENT_LIST = "Reading the list of documents";
    public const string LOOKING = "Looking through the files";

    private readonly string _manifest;
    private readonly List<KeyValuePair<string, string>> _documents;

    /// <param name="documentNames">Each staged document file by its staged name, with the document's own name (<see cref="RunDocumentFiles.DocumentNames"/>).</param>
    public ReportAgentStepLabeller(string executionId, IReadOnlyDictionary<string, string> documentNames)
    {
        _manifest = RunDocumentFiles.ManifestName(executionId);
        _documents = [.. documentNames.OrderByDescending(static pair => pair.Key.Length)];
    }

    public AgentActivityStep? LabelToolCall(AgentActivityToolCall call)
    {
        return call.ToolName switch
        {
            AgentTraceToolNames.READ => new AgentActivityStep(Label(call.FilePath ?? string.Empty, isCommand: false)),
            AgentTraceToolNames.BASH => new AgentActivityStep(Label(call.Command ?? string.Empty, isCommand: true)),
            _ => new AgentActivityStep(LOOKING),
        };
    }

    public AgentActivityStep? LabelRemark(string text)
    {
        return AgentActivityStep.Hidden;
    }

    private string Label(string text, bool isCommand)
    {
        if (text.Contains(_manifest, StringComparison.Ordinal))
        {
            return READING_DOCUMENT_LIST;
        }

        List<string> documents = [.. _documents
            .Where(file => text.Contains(file.Key, StringComparison.Ordinal))
            .Select(static file => file.Value)
            .Distinct(StringComparer.Ordinal)];
        bool searches = isCommand && Search().IsMatch(text);
        if (documents.Count > 1)
        {
            return SEARCHING_DOCUMENTS;
        }

        if (documents.Count == 1)
        {
            if (searches)
            {
                return Format(SEARCHING, documents[0]);
            }

            return PageOf(text) is int page ? Format(READING_PAGE, documents[0], page) : Format(READING, documents[0]);
        }

        if (text.Contains(ReportTurnFiles.REPORT_FILE, StringComparison.Ordinal))
        {
            return READING_REPORT;
        }

        if (text.Contains(ReportTurnFiles.DATA_FILE, StringComparison.Ordinal))
        {
            return READING_DATA;
        }

        if (text.Contains(ReportTurnFiles.SEARCH_FILE, StringComparison.Ordinal))
        {
            return READING_SEARCH;
        }

        return searches ? SEARCHING_DOCUMENTS : LOOKING;
    }

    private static int? PageOf(string text)
    {
        Match match = PageNumber().Match(text);
        return match.Success && int.TryParse(match.Groups["page"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int page)
            ? page
            : null;
    }

    private static string Format(string template, params object[] values)
    {
        return string.Format(CultureInfo.InvariantCulture, template, values);
    }

    [GeneratedRegex(@"\b(grep|rg|egrep|awk)\b")]
    private static partial Regex Search();

    [GeneratedRegex(@"page[ _-]?(?<page>\d{1,5})\b", RegexOptions.IgnoreCase)]
    private static partial Regex PageNumber();
}
