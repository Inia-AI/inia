using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using IniaAi.Application.RunDocuments;
using IniaAi.Common;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using IniaAi.Core.Workflows.Strategies.ParallelAi;
using IniaAi.Core.Workflows.Strategies.Perplexity;
using IniaAi.Domain.Entities.Citations;
using IniaAi.Domain.Entities.Citations.Sources;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows.Blocks;
using IniaAi.Domain.Entities.Workflows.Enums;
using IniaAi.Domain.Specifications.WorkflowExecutions;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The files a report turn stages, read only, and nothing of the workflow: <c>report.json</c>, a map
/// of the report's sections and paragraphs; <c>data.json</c>, the run's data outputs under neutral
/// names; <c>search.json</c>, the stored search responses; and the run's documents through
/// <see cref="RunDocumentStager"/>, each class by its display name. No file holds a block's id,
/// name or tag, a class key, a prompt or a stored key.
/// </summary>
public sealed class ReportTurnFiles
{
    public const string REPORT_FILE = "report.json";
    public const string DATA_FILE = "data.json";
    public const string SEARCH_FILE = "search.json";

    private const string JSON_MEDIA_TYPE = "application/json";
    private const string DATA_NAME = "data-{0}";
    private const string SEARCH_NAME = "search-{0}";
    /// <summary>A Parallel task result's run: who asked and with what metadata, nothing of the answer.</summary>
    private const string RUN = "run";

    private static readonly JsonSerializerOptions _options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IUserDataUnitOfWork _userData;
    private readonly RunDocumentStager _documents;
    private readonly RunDocumentRules _rules;

    public ReportTurnFiles(IUserDataUnitOfWork userData, RunDocumentStager documents, IOptions<ReportAgentSettings> settings)
    {
        _userData = userData;
        _documents = documents;
        _rules = new RunDocumentRules(MessageBytes(settings.Value), RequiresText: false, ClassDisplayNames: true)
        {
            ReportReaderView = true,
        };
    }

    /// <summary>What one message stages at most: the budget a caller builds with <see cref="RunDocumentBudget.ForMessage"/>.</summary>
    public static long MessageBytes(ReportAgentSettings settings)
    {
        return (long)settings.MaxDocumentsMegabytesPerMessage * RunDocumentFiles.BYTES_PER_MEGABYTE;
    }

    /// <summary>
    /// The report's files within <paramref name="budget"/>; null when the organization has no report
    /// for the run. <c>report.json</c> is always staged and lists a data or search file left out.
    /// Only the documents the report's reader sees are staged, and no file names a citation of another.
    /// </summary>
    public async Task<ReportTurnStaged?> StageAsync(
        string organizationId,
        string executionId,
        RunDocumentBudget budget,
        CancellationToken cancellationToken)
    {
        WorkflowReport? report = await _userData.Repository<WorkflowReport>()
            .GetFirstOrDefaultAsync(new WorkflowReportWithDetailsSpec(executionId, organizationId, withDataOutputs: true), cancellationToken);
        if (report is null)
        {
            return null;
        }

        List<RunDocument> documents = await _documents.ReportDocumentsAsync(organizationId, executionId, withPagesOf: null, cancellationToken) ?? [];
        HashSet<string> visible = [.. documents.Select(static document => document.Id)];
        var staged = new List<AgentRunDocument>();
        var leftOut = new List<LeftOutFile>();
        if (report.DataOutputs.Count > 0)
        {
            StageIfItFits(Json(DATA_FILE, Data(report.DataOutputs, visible)), budget, staged, leftOut);
        }

        List<JsonDocument> responses = await SearchResponsesAsync(executionId, cancellationToken);
        try
        {
            if (responses.Count > 0)
            {
                StageIfItFits(Json(SEARCH_FILE, Search(responses)), budget, staged, leftOut);
            }
        }
        finally
        {
            foreach (JsonDocument response in responses)
            {
                response.Dispose();
            }
        }

        AgentRunDocument map = Json(REPORT_FILE, Map(executionId, report, leftOut, visible));
        budget.Charge(map.Content.Length);
        staged.Insert(0, map);

        RunDocumentFiles files = await _documents.StageAsync(executionId, documents, budget, _rules, cancellationToken);
        return new ReportTurnStaged([.. staged, .. files.Documents], files.DocumentNames);
    }

    private static void StageIfItFits(AgentRunDocument file, RunDocumentBudget budget, List<AgentRunDocument> staged, List<LeftOutFile> leftOut)
    {
        if (!budget.TryCharge(file.Content.Length))
        {
            leftOut.Add(new LeftOutFile(file.Name, file.Content.Length, RunDocumentFiles.BUDGET_USED));
            return;
        }

        staged.Add(file);
    }

    /// <summary>The report's sections and paragraphs, each paragraph with the SHA-256 of its stored content.</summary>
    private static object Map(string executionId, WorkflowReport report, List<LeftOutFile> leftOut, IReadOnlySet<string> visible)
    {
        return new
        {
            ExecutionId = executionId,
            Sections = report.Sections.OrderBy(static section => section.Order).Select(section => new
            {
                section.Id,
                section.Title,
                Paragraphs = section.Paragraphs.OrderBy(static paragraph => paragraph.Order).Select(paragraph => new
                {
                    paragraph.Id,
                    Subheading = paragraph.Subtitle,
                    paragraph.Kind,
                    Text = paragraph.Content,
                    Sha256 = ReportParagraphWriter.BaseOf(paragraph.Content),
                    Chart = paragraph.ChartPayload?.ChartData.Select(static point => new { point.X, point.Y, point.Series }),
                    paragraph.Sources,
                    Citations = Citations(paragraph.Citations, paragraph.CitedSourcesByBlock, visible),
                }),
            }),
            LeftOut = leftOut.Count == 0 ? null : leftOut,
        };
    }

    /// <summary>Each data output's JSON as the run produced it, named by its place in the list.</summary>
    private static object Data(IEnumerable<ReportDataOutput> outputs, IReadOnlySet<string> visible)
    {
        return outputs
            .OrderBy(static output => output.Name, StringComparer.Ordinal)
            .Select((output, index) => new
            {
                Name = string.Format(CultureInfo.InvariantCulture, DATA_NAME, index + 1),
                Json = JsonElement.Parse(output.Json),
                Citations = output.Citations.Select(citation => new
                {
                    citation.Id,
                    citation.Path,
                    citation.Value,
                    Sources = Sources(citation.Sources, output.CitedSourcesByBlock, visible),
                }),
            });
    }

    /// <summary>Each stored search response as the search service returned it, without a Parallel run's metadata.</summary>
    private static object Search(IEnumerable<JsonDocument> responses)
    {
        return responses.Select(static (response, index) =>
        {
            var body = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in response.RootElement.EnumerateObject().Where(static property => property.Name != RUN))
            {
                body[property.Name] = property.Value;
            }

            return new
            {
                Name = string.Format(CultureInfo.InvariantCulture, SEARCH_NAME, index + 1),
                Response = body,
            };
        });
    }

    /// <summary>
    /// The stored web call answers that are search responses: a Perplexity answer with its search
    /// results, or a Parallel task result with its output. Each kept document is the caller's to dispose.
    /// </summary>
    private async Task<List<JsonDocument>> SearchResponsesAsync(string executionId, CancellationToken cancellationToken)
    {
        List<string?> bodies = await _userData.Repository<Block>()
            .GetAll()
            .AsNoTracking()
            .Where(block => block.Section != null && block.Section.WorkflowId == executionId && block.Type == BlockTypes.WebApiCall)
            .OrderBy(static block => block.Section!.Order)
            .ThenBy(static block => block.Order)
            .Select(static block => block.BlockResponse == null ? null : block.BlockResponse.JsonResponse)
            .ToListAsync(cancellationToken);

        var responses = new List<JsonDocument>();
        foreach (string body in bodies.OfType<string>())
        {
            if (SearchResponse(body) is { } response)
            {
                responses.Add(response);
            }
        }

        return responses;
    }

    /// <summary>A stored answer the search services' own parsers read as one, parsed once, as a document the caller disposes.</summary>
    private static JsonDocument? SearchResponse(string body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }

        if (PerplexityResponseParser.IsAnswer(document.RootElement) || ParallelAiResponseParser.IsAnswer(document.RootElement))
        {
            return document;
        }

        document.Dispose();
        return null;
    }

    private static IEnumerable<object> Citations(IEnumerable<Citation> citations, IReadOnlyList<BlockCitedSources> citedByBlock, IReadOnlySet<string> visible)
    {
        return citations.Select(citation => new { citation.Id, Sources = Sources(citation.Sources, citedByBlock, visible) });
    }

    /// <summary>The pages and links behind <paramref name="sources"/>: a block's own place in the chain is left out, its pages and links kept.</summary>
    private static List<CitedSource> Sources(IEnumerable<BaseSource> sources, IReadOnlyList<BlockCitedSources> citedByBlock, IReadOnlySet<string> visible)
    {
        var found = new List<CitedSource>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Collect(sources, citedByBlock, visible, seen, found);
        return found;
    }

    private static void Collect(
        IEnumerable<BaseSource> sources,
        IReadOnlyList<BlockCitedSources> citedByBlock,
        IReadOnlySet<string> visible,
        HashSet<string> seen,
        List<CitedSource> found)
    {
        foreach (BaseSource source in sources)
        {
            if (!seen.Add(source.SourceKey))
            {
                continue;
            }

            switch (source)
            {
                case DocumentSource document when document.DocumentId is null || !visible.Contains(document.DocumentId):
                    break;
                case DocumentSource document:
                    found.Add(new CitedSource(document.CitedText)
                    {
                        DocumentId = document.DocumentId,
                        Document = document.DocumentName,
                        Page = document.PageNumber,
                        FilePage = document.FilePageNumber > 0 && document.FilePageNumber != document.PageNumber ? document.FilePageNumber : null,
                    });
                    break;
                case UrlSource url:
                    found.Add(new CitedSource(url.CitedText) { Url = url.Url });
                    break;
                case BlockSource block:
                    Collect(block.MatchingSources, citedByBlock, visible, seen, found);
                    Collect(block.UpstreamSources, citedByBlock, visible, seen, found);
                    Collect(citedByBlock.Where(cited => cited.BlockId == block.BlockId).SelectMany(static cited => cited.Sources), citedByBlock, visible, seen, found);
                    break;
                default:
                    break;
            }
        }
    }

    private static AgentRunDocument Json(string name, object value)
    {
        return new AgentRunDocument(name, JsonSerializer.SerializeToUtf8Bytes(value, _options), JSON_MEDIA_TYPE);
    }

    /// <param name="Text">The words the citation quotes from the page or link.</param>
    private sealed record CitedSource(string Text)
    {
        public string? DocumentId { get; init; }

        public string? Document { get; init; }

        public int? Page { get; init; }

        public int? FilePage { get; init; }

        public string? Url { get; init; }
    }

    private sealed record LeftOutFile(string File, long Bytes, string Reason);
}

/// <param name="Files">What the turn stages, the report's files first.</param>
/// <param name="DocumentNames">Each staged document file, original or page text, by its staged name, with the document's own name.</param>
public sealed record ReportTurnStaged(IReadOnlyList<AgentRunDocument> Files, IReadOnlyDictionary<string, string> DocumentNames);
