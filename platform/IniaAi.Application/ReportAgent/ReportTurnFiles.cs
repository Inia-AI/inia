using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Application.RunDocuments;
using IniaAi.Common;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using IniaAi.Core.Workflows.Strategies.ParallelAi;
using IniaAi.Core.Workflows.Strategies.Perplexity;
using IniaAi.Domain.Entities.Citations;
using IniaAi.Domain.Entities.Citations.Sources;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.Entities.Workflows.Blocks;
using IniaAi.Domain.Entities.Workflows.Enums;
using IniaAi.Domain.Enums;
using IniaAi.Domain.Specifications.WorkflowExecutions;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.FileFormats.Excel.CellCheck;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The files a report turn stages, read only, and nothing of the workflow: <c>report.json</c>, a map
/// of the report's sections and paragraphs; <c>changes.md</c>, the sets of Inia's changes accepted
/// on the report; <c>draft.md</c>, the conversation's open draft and its changes that are not in
/// the report; <c>data.json</c>, the run's data outputs under neutral
/// names; <c>search.json</c>, the stored search responses; and the run's documents through
/// <see cref="RunDocumentStager"/>, each class by its display name. No file holds a block's id,
/// name or tag, a class key, a prompt or a stored key.
/// </summary>
public sealed class ReportTurnFiles
{
    public const string REPORT_FILE = "report.json";
    public const string DATA_FILE = "data.json";
    public const string SEARCH_FILE = "search.json";
    public const string CHANGES_FILE = "changes.md";
    public const string DRAFT_FILE = "draft.md";

    private const string JSON_MEDIA_TYPE = "application/json";
    private const string MARKDOWN_MEDIA_TYPE = "text/markdown";
    private const string CHANGES_TITLE = "# Changes accepted on this report";
    private const string NO_CHANGES = "No change Inia proposed has been accepted on this report. Its text is as the run wrote it, or as analysts edited it by hand.";
    private const string CHANGES_INTRO = "Each set below was proposed by Inia and accepted by an analyst, oldest first. The text in report.json already holds every change. A change an analyst later restored is not listed.";
    private const string SET_HEADING = "## {0:yyyy-MM-dd HH:mm} UTC, asked by {1}, accepted by {2}: {3}";
    private const string ITEM_HEADING = "### {0} / {1} (paragraph {2})";
    private const string WORKBOOK_HEADING = "### Workbook {0} (workbook {1})";
    private const string CELLS_LABEL = "Cells:";
    private const string UNCHECKED_CELLS_LABEL = "Cells, with the values the platform last read in a file of yours. These values are unchecked, so check each against what the analyst asked. No file of yours has given a value for a cell that has none here:";
    private const string MOVED_LABEL = "Results that moved:";
    private const string CELL_LINE = "- {0}: {1} to {2}";
    private const string LISTED_CELL_LINE = "- {0}";
    private const string MORE_MOVED_LINE = "- and {0} more results that moved, not listed here";
    private const string QUOTING_LABEL = "Paragraphs that quote it: ";
    private const string NOT_CHECKED = "Not checked yet: the platform checks the file when the message that proposed it answers.";
    private const string CHECK_FAILED = "The file did not pass the platform's check, so the analyst cannot download it. A new proposal for this workbook replaces this change.";
    private const string CHECK_PASSED = "The file passed the platform's check.";
    private const string EMPTY_VALUE = "(empty)";
    private const string LIST_SEPARATOR = ", ";
    private const string DRAFT_TITLE = "# Your draft in this conversation";
    private const string NO_DRAFT = "No draft is open. Your next proposal starts one.";
    private const string DRAFT_INTRO = "The analyst has not accepted these changes yet, and report.json does not hold them. The analyst accepts or discards the draft whole. A new proposal for one of these paragraphs replaces its change: start from its After text, and send the paragraph's sha256 from report.json as the base. To take a paragraph out of the draft, send its Before text. A new proposal for one of these workbooks replaces its change too: edit the staged workbook again, make these changes in it too, and list every cell, these included. When the analyst no longer wants one of them, name its cell in withdrawnCells instead.";
    private const string DRAFT_BLOCKED = "The analyst cannot accept this draft yet. The message that last proposed the changes marked \"Must be proposed again\" did not finish, so nobody checked them. Propose each of them again, even when its text stays the same, or take the paragraph out of the draft.";
    private const string PROPOSE_AGAIN = "**Must be proposed again.** The message that proposed this change did not finish.";
    private const string NOT_IN_REPORT_TITLE = "# Your changes that are not in the report";
    private const string NOTHING_LEFT_OUT = "None.";
    private const string NOT_IN_REPORT_INTRO = "You proposed these changes earlier in this conversation, and none of them is in the report. Never answer as if one of them stands. Propose one again only when the analyst asks for it.";
    private const string DISCARDED_HEADING = "## Discarded by the analyst: {0}";
    private const string STALE_HEADING = "## Not accepted, because the report changed after you proposed them: {0}";
    private const string RESTORED_HEADING = "## Accepted, then undone by the analyst: {0}";
    private const string WAITING_HEADING = "## Proposed earlier, outside your draft, and still waiting for the analyst: {0}";
    private const string OLDER_LEFT_OUT = "{0} older sets of changes are left out.";
    private const int MAX_LEFT_SETS = 10;
    private const string UNNAMED = "(no title)";
    private const string AN_ANALYST = "an analyst";
    private const string EMAIL_SIGN = "@";
    private const string BLANK_LINE = "\n\n";
    private const string EXPLANATION_LABEL = "Explanation:";
    private const string BEFORE_LABEL = "Before:";
    private const string AFTER_LABEL = "After:";
    private const string QUOTE_PREFIX = "> ";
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
    private readonly IUserDisplayNameResolver _names;

    public ReportTurnFiles(IUserDataUnitOfWork userData, RunDocumentStager documents, IOptions<ReportAgentSettings> settings, IUserDisplayNameResolver names)
    {
        _userData = userData;
        _documents = documents;
        _names = names;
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
    /// for the run. <c>report.json</c>, <c>changes.md</c> and the conversation's <c>draft.md</c> are
    /// always staged, and count toward the budget; <c>report.json</c> lists a data or search file left out.
    /// Only the documents the report's reader sees are staged, and no file names a citation of another.
    /// </summary>
    public async Task<ReportTurnStaged?> StageAsync(
        string organizationId,
        string executionId,
        string conversationId,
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
        AgentRunDocument changes = new(CHANGES_FILE, Encoding.UTF8.GetBytes(await ChangesAsync(organizationId, executionId, cancellationToken)), MARKDOWN_MEDIA_TYPE);
        budget.Charge(changes.Content.Length);
        AgentRunDocument draft = new(DRAFT_FILE, Encoding.UTF8.GetBytes(await DraftAsync(organizationId, executionId, conversationId, cancellationToken)), MARKDOWN_MEDIA_TYPE);
        budget.Charge(draft.Content.Length);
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

        AgentRunDocument map = Json(REPORT_FILE, Map(executionId, report, leftOut));
        budget.Charge(map.Content.Length);
        staged.InsertRange(0, [map, changes, draft]);

        RunDocumentFiles files = await _documents.StageAsync(executionId, documents, budget, _rules, cancellationToken);
        return new ReportTurnStaged([.. staged, .. files.Documents], files.DocumentNames);
    }

    /// <summary>
    /// <c>changes.md</c>: each set accepted on the run and not restored, oldest first, with when it
    /// was accepted, who asked and who accepted by name (never an email address), and for each
    /// paragraph where it is, Inia's explanation, and the text before and after.
    /// </summary>
    private async Task<string> ChangesAsync(string organizationId, string executionId, CancellationToken cancellationToken)
    {
        List<ReportProposalSet> sets = await _userData.Repository<ReportProposalSet>()
            .GetAll()
            .AsNoTracking()
            .Include(static set => set.Items)
            .Include(static set => set.Turn)
            .Where(set => set.OrganizationId == organizationId && set.WorkflowExecutionId == executionId && set.State == ReportProposalSetState.Accepted)
            .OrderBy(static set => set.DecidedAt)
            .ToListAsync(cancellationToken);
        var text = new StringBuilder(CHANGES_TITLE).Append(BLANK_LINE);
        if (sets.Count == 0)
        {
            return text.Append(NO_CHANGES).Append('\n').ToString();
        }

        Dictionary<string, ProposalPlace> places = await ReportProposalSetViews.PlacesAsync(
            _userData, organizationId, executionId, sets.SelectMany(static set => set.Items), cancellationToken);
        IReadOnlyDictionary<string, string> names = await _names.ResolveAsync(
            [.. sets.SelectMany(static set => new[] { set.Turn?.UserId ?? string.Empty, set.DecidedByUserId ?? string.Empty })],
            cancellationToken);

        _ = text.Append(CHANGES_INTRO).Append(BLANK_LINE);
        foreach (ReportProposalSet set in sets)
        {
            _ = text.AppendFormat(
                CultureInfo.InvariantCulture,
                SET_HEADING,
                set.DecidedAt ?? set.CreatedAt,
                NameOf(names, set.Turn?.UserId),
                NameOf(names, set.DecidedByUserId),
                ReportProposalSetViews.Summary(set.Items)).Append(BLANK_LINE);
            AppendItems(text, set.Items, places);
        }

        return text.ToString();
    }

    /// <summary>
    /// <c>draft.md</c>: the conversation's open draft, each paragraph with where it is, Inia's
    /// explanation, and the text before and after; then the conversation's most recent sets that are
    /// not in the report, oldest first: discarded, gone stale, accepted and undone, or an older open set
    /// the draft does not hold.
    /// </summary>
    private async Task<string> DraftAsync(string organizationId, string executionId, string conversationId, CancellationToken cancellationToken)
    {
        List<ReportProposalSet> sets = await _userData.Repository<ReportProposalSet>()
            .GetAll()
            .AsNoTracking()
            .Include(static set => set.Items)
            .Where(set => set.OrganizationId == organizationId
                && set.WorkflowExecutionId == executionId
                && set.ConversationId == conversationId
                && set.State != ReportProposalSetState.Accepted)
            .OrderBy(static set => set.CreatedAt)
            .ToListAsync(cancellationToken);
        _ = sets.RemoveAll(static set => set.State == ReportProposalSetState.Open && !set.Changes.Any());
        Dictionary<string, ProposalPlace> places = sets.Count == 0
            ? []
            : await ReportProposalSetViews.PlacesAsync(_userData, organizationId, executionId, sets.SelectMany(static set => set.Changes), cancellationToken);

        var text = new StringBuilder(DRAFT_TITLE).Append(BLANK_LINE);
        ReportProposalSet? draft = sets.LastOrDefault(static set => set.State == ReportProposalSetState.Open);
        if (draft is null)
        {
            _ = text.Append(NO_DRAFT).Append(BLANK_LINE);
        }
        else
        {
            HashSet<string> unfinished = await ReportProposalSetViews.UnfinishedTurnIdsAsync(_userData, [draft], cancellationToken);
            HashSet<string> blocked = [.. draft.Changes.Where(item => unfinished.Contains(ReportProposalSetViews.WriterOf(item, draft))).Select(static item => item.Id)];
            _ = text.Append(DRAFT_INTRO).Append(BLANK_LINE);
            if (blocked.Count > 0)
            {
                _ = text.Append(DRAFT_BLOCKED).Append(BLANK_LINE);
            }

            AppendItems(text, draft.Items, places, blocked);
        }

        _ = text.Append(NOT_IN_REPORT_TITLE).Append(BLANK_LINE);
        List<ReportProposalSet> left = [.. sets.Where(set => set != draft)];
        if (left.Count == 0)
        {
            return text.Append(NOTHING_LEFT_OUT).Append('\n').ToString();
        }

        _ = text.Append(NOT_IN_REPORT_INTRO).Append(BLANK_LINE);
        if (left.Count > MAX_LEFT_SETS)
        {
            _ = text.AppendFormat(CultureInfo.InvariantCulture, OLDER_LEFT_OUT, left.Count - MAX_LEFT_SETS).Append(BLANK_LINE);
            left = left[^MAX_LEFT_SETS..];
        }

        foreach (ReportProposalSet set in left)
        {
            string heading = set.State switch
            {
                ReportProposalSetState.Discarded => DISCARDED_HEADING,
                ReportProposalSetState.Restored => RESTORED_HEADING,
                ReportProposalSetState.Open => WAITING_HEADING,
                _ => STALE_HEADING,
            };
            _ = text.AppendFormat(CultureInfo.InvariantCulture, heading, ReportProposalSetViews.Summary(set.Items)).Append(BLANK_LINE);
            AppendItems(text, set.Items, places);
        }

        return text.ToString();
    }

    /// <summary>
    /// Each paragraph item in paragraph id order, with where it is, Inia's explanation, and the text
    /// before and after; then each workbook item, with its cells and where its check stands. An item
    /// of <paramref name="blocked"/> says that it must be proposed again.
    /// </summary>
    private static void AppendItems(StringBuilder text, IEnumerable<ReportProposalItem> items, Dictionary<string, ProposalPlace> places, HashSet<string>? blocked = null)
    {
        List<ReportProposalItem> all = [.. items.OrderBy(static item => item.TargetId, StringComparer.Ordinal)];
        foreach (ReportProposalItem item in all.Where(static item => item.Kind == ReportProposalItemKind.Paragraph))
        {
            ProposalPlace? place = places.GetValueOrDefault(item.TargetId);
            _ = text.AppendFormat(
                CultureInfo.InvariantCulture,
                ITEM_HEADING,
                string.IsNullOrWhiteSpace(place?.Section) ? UNNAMED : ReportPromptText.OneLine(place.Section),
                string.IsNullOrWhiteSpace(place?.Subheading) ? UNNAMED : ReportPromptText.OneLine(place.Subheading),
                item.TargetId).Append(BLANK_LINE);
            AppendBlocked(text, item, blocked);
            AppendQuoted(text, EXPLANATION_LABEL, item.Explanation);
            AppendQuoted(text, BEFORE_LABEL, item.OldContent);
            AppendQuoted(text, AFTER_LABEL, item.NewContent);
        }

        foreach (ReportProposalItem item in all.Where(static item => item.Kind == ReportProposalItemKind.Workbook))
        {
            AppendWorkbook(text, item, blocked);
        }
    }

    private static void AppendBlocked(StringBuilder text, ReportProposalItem item, HashSet<string>? blocked)
    {
        if (blocked?.Contains(item.Id) == true)
        {
            _ = text.Append(PROPOSE_AGAIN).Append(BLANK_LINE);
        }
    }

    /// <summary>A workbook item: its name and id, Inia's explanation, the cells before and after as last read, and the quoting paragraphs.</summary>
    internal static void AppendWorkbook(StringBuilder text, ReportProposalItem item, HashSet<string>? blocked = null)
    {
        ReportWorkbookProposal? proposal = ReportWorkbookProposal.FromJson(item.NewContent);
        ReportWorkbookCheck? check = proposal?.Check;
        _ = text.AppendFormat(CultureInfo.InvariantCulture, WORKBOOK_HEADING, ReportPromptText.OneLine(proposal?.WorkbookName ?? UNNAMED), item.TargetId).Append(BLANK_LINE);
        AppendBlocked(text, item, blocked);
        AppendQuoted(text, EXPLANATION_LABEL, item.Explanation);
        bool isUnchecked = check is not { Passed: true } && proposal?.LastReadCells().Count > 0;
        _ = text.Append(isUnchecked ? UNCHECKED_CELLS_LABEL : CELLS_LABEL).Append('\n');
        if (check is { Passed: true })
        {
            foreach (ChangedCell cell in check.Cells)
            {
                AppendCell(text, cell);
            }

            if (check.MovedResults.Count > 0)
            {
                _ = text.Append('\n').Append(MOVED_LABEL).Append('\n');
                foreach (MovedResult moved in check.MovedResults)
                {
                    _ = text.AppendFormat(CultureInfo.InvariantCulture, CELL_LINE, ReportPromptText.OneLine(moved.Cell), ReportPromptText.OneLine(moved.OldValue ?? EMPTY_VALUE), ReportPromptText.OneLine(moved.NewValue ?? EMPTY_VALUE)).Append('\n');
                }

                if (check.MovedResultCount > check.MovedResults.Count)
                {
                    _ = text.AppendFormat(CultureInfo.InvariantCulture, MORE_MOVED_LINE, check.MovedResultCount - check.MovedResults.Count).Append('\n');
                }
            }
        }
        else
        {
            Dictionary<string, ChangedCell> read = (proposal?.LastReadCells() ?? [])
                .DistinctBy(static cell => ReportWorkbookProposal.CellKey(cell.Cell), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static cell => ReportWorkbookProposal.CellKey(cell.Cell), StringComparer.OrdinalIgnoreCase);
            foreach (string cell in proposal?.Cells ?? [])
            {
                if (read.TryGetValue(ReportWorkbookProposal.CellKey(cell), out ChangedCell? value))
                {
                    AppendCell(text, value);
                }
                else
                {
                    _ = text.AppendFormat(CultureInfo.InvariantCulture, LISTED_CELL_LINE, ReportPromptText.OneLine(cell)).Append('\n');
                }
            }
        }

        _ = text.Append('\n');
        if (proposal?.ParagraphIds is { Count: > 0 } quoting)
        {
            _ = text.Append(QUOTING_LABEL).Append(string.Join(LIST_SEPARATOR, quoting)).Append(BLANK_LINE);
        }

        _ = text.Append(check switch
        {
            null => NOT_CHECKED,
            { Passed: true } => CHECK_PASSED,
            _ => CHECK_FAILED,
        }).Append(BLANK_LINE);
    }

    private static void AppendCell(StringBuilder text, ChangedCell cell)
    {
        _ = text.AppendFormat(CultureInfo.InvariantCulture, CELL_LINE, ReportPromptText.OneLine(cell.Cell), ReportPromptText.OneLine(cell.OldFormula ?? cell.OldValue ?? EMPTY_VALUE), ReportPromptText.OneLine(cell.NewFormula ?? cell.NewValue ?? EMPTY_VALUE)).Append('\n');
    }

    /// <summary>The user's name, or "an analyst" when the user is gone or the only name known is an email address.</summary>
    private static string NameOf(IReadOnlyDictionary<string, string> names, string? userId)
    {
        return userId is not null && names.TryGetValue(userId, out string? name) && !name.Contains(EMAIL_SIGN, StringComparison.Ordinal) && name != userId
            ? ReportPromptText.OneLine(name)
            : AN_ANALYST;
    }

    /// <summary>Text the platform did not write, every line of it behind the quote mark, so no line of it reads as the file's own.</summary>
    private static void AppendQuoted(StringBuilder text, string label, string? content)
    {
        _ = text.Append(label).Append('\n');
        foreach (string line in (content ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
        {
            _ = text.Append(QUOTE_PREFIX).Append(line).Append('\n');
        }

        _ = text.Append('\n');
    }

    private static void StageIfItFits(AgentRunDocument file, RunDocumentBudget budget, List<AgentRunDocument> staged, List<LeftOutFile> leftOut)
    {
        if (!budget.TryCharge(file.Content.Length))
        {
            leftOut.Add(new LeftOutFile(file.Name, file.Content.Length, RunDocumentFiles.RefusalReason(budget)));
            return;
        }

        staged.Add(file);
    }

    /// <summary>
    /// The report's sections that hold paragraphs, and their paragraphs, each with the SHA-256 of its
    /// stored content. A paragraph without a subheading takes its section's title: its own title is
    /// its block's name. The text keeps its fact markers; the sources behind them are not written.
    /// </summary>
    private static object Map(string executionId, WorkflowReport report, List<LeftOutFile> leftOut)
    {
        return new
        {
            ExecutionId = executionId,
            Sections = report.Sections.Where(static section => section.Paragraphs.Count > 0).OrderBy(static section => section.Order).Select(static section => new
            {
                section.Id,
                section.Title,
                Paragraphs = section.Paragraphs.OrderBy(static paragraph => paragraph.Order).Select(paragraph => new
                {
                    paragraph.Id,
                    Subheading = paragraph.Subtitle ?? section.Title,
                    paragraph.Kind,
                    Text = paragraph.Content,
                    Sha256 = ReportParagraphWriter.BaseOf(paragraph.Content),
                    Chart = paragraph.ChartPayload?.ChartData.Select(static point => new { point.X, point.Y, point.Series }),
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
