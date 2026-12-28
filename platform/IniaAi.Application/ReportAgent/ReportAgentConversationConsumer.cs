using System.Globalization;
using System.Text.Json;
using ErrorOr;
using IniaAi.Application.Common.AgentConversations;
using IniaAi.Application.RunDocuments;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Common.Interfaces.Services.AgentRuntime.Activity;
using IniaAi.Common.Resources;
using IniaAi.Configuration.Platform;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.TokenUsage.Enums;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TokenExecutionContext = IniaAi.Domain.Entities.TokenUsage.Enums.ExecutionContext;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Inia's part of a report turn: the report's policy and billing, the run's files read only
/// (<see cref="ReportTurnFiles"/>), the instructions, the place the message points at, what changed
/// since Inia's last answer (<see cref="ReportSinceLastAnswer"/>), and the
/// answer made safe with its citations resolved when the turn completes. Each round ends at the
/// figure check (<see cref="ReportFigureGate"/>), which may send Inia up to three more; when one of those fails or is
/// stopped, the draft goes back to what the last check saw (<see cref="ReportDraftRestore"/>). The instructions tell Inia
/// how to propose a change only when the turn is offered the tool (<see cref="ReportAgentTools.Offered"/>),
/// and such a turn carries a token to the platform's MCP server.
/// </summary>
public sealed class ReportAgentConversationConsumer : IAgentConversationConsumer
{
    public const string BILLING_DESCRIPTION = "Inia message on a report";
    public const string SYSTEM_PROMPT_RESOURCE = "report-agent-system-prompt.md";
    public const string PROPOSALS_RESOURCE = "report-agent-proposals.md";
    public const string EXPLAIN_ONLY_RESOURCE = "report-agent-explain-only.md";
    public const string WORKBOOKS_RESOURCE = "report-agent-workbooks.md";
    public const string LOOKUPS_RESOURCE = "report-agent-lookups.md";

    private const string PARAGRAPH_PLACE = "The analyst points at the paragraph \"{0}\" of the section \"{1}\" (paragraph id {2}) and selected:\n> {3}";
    private const string DOCUMENT_PLACE = "The analyst points at \"{0}\", page {1}, and selected:\n> {2}";
    private const string PART_SEPARATOR = "\n\n";

    private static readonly Lazy<string> _systemPrompt = new(() => ReadResource(SYSTEM_PROMPT_RESOURCE));
    private static readonly Lazy<string> _proposals = new(() => ReadResource(PROPOSALS_RESOURCE));
    private static readonly Lazy<string> _explainOnly = new(() => ReadResource(EXPLAIN_ONLY_RESOURCE));
    private static readonly Lazy<string> _workbooks = new(() => ReadResource(WORKBOOKS_RESOURCE));
    private static readonly Lazy<string> _lookups = new(() => ReadResource(LOOKUPS_RESOURCE));

    private readonly IUserDataUnitOfWork _userData;
    private readonly ReportAgentSettings _settings;
    private readonly ReportTurnFiles _files;
    private readonly ReportAgentCitations _citations;
    private readonly IReportAgentSpend _spend;
    private readonly IReadOnlyList<string> _offered;
    private readonly ReportFigureGate _gate;
    private readonly ReportSinceLastAnswer _sinceLastAnswer;
    private readonly ReportDraftRestore _restore;
    private readonly ReportPendingWorkbooks _pending;

    public ReportAgentConversationConsumer(
        IUserDataUnitOfWork userData,
        IOptions<ReportAgentSettings> settings,
        IOptions<AgentRuntimeSettings> runtime,
        ReportTurnFiles files,
        ReportAgentCitations citations,
        IReportAgentSpend spend,
        ReportFigureGate gate,
        ReportSinceLastAnswer sinceLastAnswer,
        ReportDraftRestore restore,
        ReportPendingWorkbooks pending)
    {
        _userData = userData;
        _settings = settings.Value;
        _offered = ReportAgentTools.Offered(runtime.Value.McpServerUrl);
        _files = files;
        _citations = citations;
        _spend = spend;
        _gate = gate;
        _sinceLastAnswer = sinceLastAnswer;
        _restore = restore;
        _pending = pending;
    }

    /// <summary>
    /// The instructions of a turn offered <paramref name="tools"/>: how to propose a change when the
    /// turn may call <see cref="ReportAgentTools.PROPOSE_PARAGRAPH_EDIT"/>, otherwise that Inia
    /// explains and suggests and changes nothing; and how to edit, check and propose a workbook when
    /// it may call <see cref="ReportAgentTools.PROPOSE_WORKBOOK_EDIT"/>; and how to look up and cite
    /// outside data when it may call <see cref="ReportAgentTools.FX_RATE"/> and
    /// <see cref="ReportAgentTools.MARKET_DATA"/>.
    /// </summary>
    public static string SystemPromptFor(IReadOnlyCollection<string> tools)
    {
        string proposing = tools.Contains(ReportAgentTools.PROPOSE_PARAGRAPH_EDIT) ? _proposals.Value : _explainOnly.Value;
        string workbooks = tools.Contains(ReportAgentTools.PROPOSE_WORKBOOK_EDIT) ? _workbooks.Value : string.Empty;
        string lookups = tools.Contains(ReportAgentTools.FX_RATE) && tools.Contains(ReportAgentTools.MARKET_DATA) ? _lookups.Value : string.Empty;
        return _systemPrompt.Value + proposing + workbooks + lookups;
    }

    /// <summary>The text of one of the instruction resources.</summary>
    public static string ReadResource(string name)
    {
        using var reader = new StreamReader(typeof(ReportAgentConversationConsumer).Assembly.ReadResource(name));
        return reader.ReadToEnd();
    }

    public string Purpose => ReportAgentConversation.PURPOSE;

    public AgentConversationPolicy Policy => ReportAgentConversation.Policy(_settings);

    public AgentConversationBilling Billing(AgentConversation conversation)
    {
        return new AgentConversationBilling(UsageType.LlmReportAgentChat, TokenExecutionContext.ReportAgent, BILLING_DESCRIPTION)
        {
            WorkflowExecutionId = conversation.SubjectId,
        };
    }

    /// <summary>A message starts only while the organization's spend leaves room for it (<see cref="IReportAgentSpend"/>).</summary>
    public Task<ErrorOr<Success>> AdmitAsync(AgentConversationSubmission submission, AgentConversation conversation, CancellationToken cancellationToken)
    {
        string executionId = conversation.SubjectId
            ?? throw new InvalidOperationException($"Report conversation '{conversation.Id}' names no run");
        return _spend.ReserveAsync(conversation.OrganizationId, executionId, cancellationToken);
    }

    /// <summary>
    /// A message that ended unfinished leaves the draft's workbooks as the last finished message
    /// checked them, and the paragraphs it took out of the draft in it.
    /// </summary>
    public Task TurnUnfinishedAsync(string turnId, CancellationToken cancellationToken)
    {
        return _restore.RestoreAsync(turnId, cancellationToken);
    }

    /// <summary>The checked workbooks nobody accepted go with the conversation whose drafts hold them.</summary>
    public Task ConversationDeletingAsync(AgentConversation conversation, CancellationToken cancellationToken)
    {
        return _pending.DeleteOfConversationAsync(conversation.OrganizationId, conversation.Id, cancellationToken);
    }

    /// <summary>Checked workbooks that no draft names any more, such as those of a report deleted with its conversations.</summary>
    public Task SweepLeftoversAsync(CancellationToken cancellationToken)
    {
        return _pending.DeleteOrphansAsync(cancellationToken);
    }

    public async Task<AgentConversationTurnRequest> StageTurnAsync(
        AgentConversationTurn turn,
        AgentConversation conversation,
        CancellationToken cancellationToken)
    {
        string executionId = conversation.SubjectId
            ?? throw new InvalidOperationException($"Report conversation '{conversation.Id}' names no run");
        await _restore.RestoreUnfinishedAsync(conversation.Id, cancellationToken);
        RunDocumentBudget budget = RunDocumentBudget.ForMessage(ReportTurnFiles.MessageBytes(_settings), [], []);
        ReportTurnStaged staged = await _files.StageAsync(conversation.OrganizationId, executionId, conversation.Id, budget, cancellationToken)
            ?? throw new InvalidOperationException($"The report of conversation '{conversation.Id}' no longer exists");

        string? placeJson = await _userData.Repository<ReportAgentTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.TurnId == turn.Id && row.ConversationId == conversation.Id)
            .Select(static row => row.PlaceJson)
            .SingleOrDefaultAsync(cancellationToken);
        ReportAgentPlaceDto? place = placeJson is null ? null : JsonSerializer.Deserialize<ReportAgentPlaceDto>(placeJson, JsonSerializerOptions.Web);
        string? sinceLastAnswer = await _sinceLastAnswer.NoteAsync(conversation.OrganizationId, executionId, conversation.Id, turn.Number, cancellationToken);

        return new AgentConversationTurnRequest(turn.Id, Prompt(turn.UserMessage, place, sinceLastAnswer))
        {
            SystemPrompt = SystemPromptFor(_offered),
            PlatformTools = _offered.Count > 0,
            Documents = staged.Files,
            Limits = _settings.Limits(),
            LiveActivity = new AgentRunLiveActivityOptions
            {
                PublishInterval = _settings.LiveStepsIntervalMilliseconds > 0
                    ? TimeSpan.FromMilliseconds(_settings.LiveStepsIntervalMilliseconds)
                    : null,
                Projection = new AgentActivityProjectionOptions
                {
                    StepLabeller = new ReportAgentStepLabeller(executionId, staged.DocumentNames),
                },
            },
            ReviewRound = (round, token) => _gate.ReviewAsync(turn, conversation.OrganizationId, executionId, round, token),
            ReturnToReviewed = token => _restore.ReturnToCheckedAsync(turn.Id, token),
            MaxRounds = ReportFigureGate.MAX_ROUNDS,
            SettleAnswer = (answer, token) => SettleAsync(turn, conversation, executionId, answer, token),
        };
    }

    /// <summary>
    /// The message as Inia reads it: the place it points at, then the analyst's words, then the
    /// platform's note of what changed since Inia's last answer (<see cref="ReportSinceLastAnswer"/>).
    /// A heading, a document's name and the selected passage each stay on one line, the passage
    /// behind a quote mark, and only the platform's own note holds its tags
    /// (<see cref="ReportPromptText"/>). Only the runtime reads this; the turn keeps the analyst's words as typed.
    /// </summary>
    public static string Prompt(string message, ReportAgentPlaceDto? place, string? sinceLastAnswer = null)
    {
        string prompt = ReportPromptText.WithoutPlatformTags(message);
        if (place is not null)
        {
            string where = place.ParagraphId is not null
                ? string.Format(CultureInfo.InvariantCulture, PARAGRAPH_PLACE, ReportPromptText.OneLine(place.Subheading), ReportPromptText.OneLine(place.Section), place.ParagraphId, ReportPromptText.OneLine(place.Quote))
                : string.Format(CultureInfo.InvariantCulture, DOCUMENT_PLACE, ReportPromptText.OneLine(place.Document), place.Page, ReportPromptText.OneLine(place.Quote));
            prompt = where + PART_SEPARATOR + prompt;
        }

        return sinceLastAnswer is null ? prompt : prompt + PART_SEPARATOR + sinceLastAnswer;
    }

    /// <summary>
    /// The answer the turn keeps: without the figure check's KEEP lines, sanitised, with its
    /// citations resolved against the run's pages and stored beside the turn.
    /// </summary>
    private async Task<string> SettleAsync(
        AgentConversationTurn turn,
        AgentConversation conversation,
        string executionId,
        string answer,
        CancellationToken cancellationToken)
    {
        string clean = ReportAgentSanitiser.Sanitise(ReportFigureGate.WithoutKeepLines(answer));
        List<ReportAgentCitationDto> citations = await _citations.ResolveAsync(conversation.OrganizationId, executionId, clean, cancellationToken);

        ReportAgentTurn? row = await _userData.Repository<ReportAgentTurn>()
            .GetAll()
            .SingleOrDefaultAsync(existing => existing.TurnId == turn.Id, cancellationToken);
        if (row is null)
        {
            row = new ReportAgentTurn { TurnId = turn.Id, ConversationId = conversation.Id };
            _userData.Repository<ReportAgentTurn>().Add(row);
        }

        row.CitationsJson = JsonSerializer.Serialize(citations, JsonSerializerOptions.Web);
        _ = await _userData.CompleteAsync(cancellationToken);
        return clean;
    }
}
