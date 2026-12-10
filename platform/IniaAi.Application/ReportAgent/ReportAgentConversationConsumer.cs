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
/// (<see cref="ReportTurnFiles"/>), the instructions, the place the message points at, and the
/// answer made safe with its citations resolved when the turn completes. No MCP server, no
/// token and no tool of the platform's: this release explains and suggests, and changes nothing.
/// </summary>
public sealed class ReportAgentConversationConsumer : IAgentConversationConsumer
{
    public const string BILLING_DESCRIPTION = "Inia message on a report";
    public const string SYSTEM_PROMPT_RESOURCE = "report-agent-system-prompt.md";

    private const string PARAGRAPH_PLACE = "The analyst points at the paragraph \"{0}\" of the section \"{1}\" (paragraph id {2}) and selected: \"{3}\"";
    private const string DOCUMENT_PLACE = "The analyst points at {0}, page {1}, and selected: \"{2}\"";
    private const string PLACE_SEPARATOR = "\n\n";

    private static readonly Lazy<string> _systemPrompt = new(() =>
    {
        using var reader = new StreamReader(typeof(ReportAgentConversationConsumer).Assembly.ReadResource(SYSTEM_PROMPT_RESOURCE));
        return reader.ReadToEnd();
    });

    private readonly IUserDataUnitOfWork _userData;
    private readonly ReportAgentSettings _settings;
    private readonly ReportTurnFiles _files;
    private readonly ReportAgentCitations _citations;
    private readonly IReportAgentSpend _spend;

    public ReportAgentConversationConsumer(
        IUserDataUnitOfWork userData,
        IOptions<ReportAgentSettings> settings,
        ReportTurnFiles files,
        ReportAgentCitations citations,
        IReportAgentSpend spend)
    {
        _userData = userData;
        _settings = settings.Value;
        _files = files;
        _citations = citations;
        _spend = spend;
    }

    public static string SystemPrompt => _systemPrompt.Value;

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

    public async Task<AgentConversationTurnRequest> StageTurnAsync(
        AgentConversationTurn turn,
        AgentConversation conversation,
        CancellationToken cancellationToken)
    {
        string executionId = conversation.SubjectId
            ?? throw new InvalidOperationException($"Report conversation '{conversation.Id}' names no run");
        RunDocumentBudget budget = RunDocumentBudget.ForMessage(ReportTurnFiles.MessageBytes(_settings), [], []);
        ReportTurnStaged staged = await _files.StageAsync(conversation.OrganizationId, executionId, budget, cancellationToken)
            ?? throw new InvalidOperationException($"The report of conversation '{conversation.Id}' no longer exists");

        string? placeJson = await _userData.Repository<ReportAgentTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.TurnId == turn.Id && row.ConversationId == conversation.Id)
            .Select(static row => row.PlaceJson)
            .SingleOrDefaultAsync(cancellationToken);
        ReportAgentPlaceDto? place = placeJson is null ? null : JsonSerializer.Deserialize<ReportAgentPlaceDto>(placeJson, JsonSerializerOptions.Web);

        return new AgentConversationTurnRequest(turn.Id, Prompt(turn.UserMessage, place))
        {
            SystemPrompt = SystemPrompt,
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
            SettleAnswer = (answer, token) => SettleAsync(turn, conversation, executionId, answer, token),
        };
    }

    /// <summary>The message as Inia reads it: the place it points at, then the analyst's words.</summary>
    public static string Prompt(string message, ReportAgentPlaceDto? place)
    {
        if (place is null)
        {
            return message;
        }

        string where = place.ParagraphId is not null
            ? string.Format(CultureInfo.InvariantCulture, PARAGRAPH_PLACE, place.Subheading, place.Section, place.ParagraphId, place.Quote)
            : string.Format(CultureInfo.InvariantCulture, DOCUMENT_PLACE, place.Document, place.Page, place.Quote);
        return where + PLACE_SEPARATOR + message;
    }

    /// <summary>
    /// The answer the turn keeps: sanitised, with its citations resolved against the run's pages
    /// and stored beside the turn.
    /// </summary>
    private async Task<string> SettleAsync(
        AgentConversationTurn turn,
        AgentConversation conversation,
        string executionId,
        string answer,
        CancellationToken cancellationToken)
    {
        string clean = ReportAgentSanitiser.Sanitise(answer);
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
