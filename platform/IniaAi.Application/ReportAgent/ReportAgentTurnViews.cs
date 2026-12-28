using System.Text.Json;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Common.Interfaces.Services.AgentRuntime.Activity;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// A report conversation's turns as the API returns them: each with its place, how it stands or
/// ended with a plain reason, Inia's sanitised answer and citations once it completed, its steps:
/// those so far while it runs, all of them once it settled, with the newest as the step line, and
/// the set of changes Inia proposed once the request settled.
/// </summary>
public sealed class ReportAgentTurnViews
{
    public const string WAITING = "waiting";
    public const string RUNNING = "running";
    public const string COMPLETED = "completed";
    public const string FAILED = "failed";
    public const string CANCELLED = "cancelled";
    public const string STOPPED_AT_CAP = "stoppedAtCap";
    public const string REFUSED = "refused";

    public const string FAILED_REASON = "Inia could not finish this answer. Send your message again.";
    public const string CANCELLED_REASON = "This message was stopped before Inia answered. Send it again to ask Inia.";
    public const string STOPPED_AT_SPENDING_REASON = "Inia reached the spending limit for one message before answering. Ask a narrower question.";
    public const string STOPPED_AT_TIME_REASON = "Inia reached the time limit for one message before answering. Ask a narrower question.";
    public const string REFUSED_REASON = "Inia declined this message. Reword it and send it again.";
    public const string REFUSED_ON_PARAGRAPH_REASON = "Inia declined this message. Reword it, or edit the paragraph yourself with the pencil beside it.";

    private readonly IUserDataUnitOfWork _userData;
    private readonly IAgentRunActivityFeed _feed;
    private readonly ReportProposalSetViews _sets;

    public ReportAgentTurnViews(IUserDataUnitOfWork userData, IAgentRunActivityFeed feed, ReportProposalSetViews sets)
    {
        _userData = userData;
        _feed = feed;
        _sets = sets;
    }

    public async Task<List<ReportAgentTurnDto>> ViewsAsync(
        AgentConversation conversation,
        IReadOnlyList<AgentConversationTurn> turns,
        CancellationToken cancellationToken)
    {
        List<string> ids = [.. turns.Select(static turn => turn.Id)];
        Dictionary<string, ReportAgentTurn> rows = await _userData.Repository<ReportAgentTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.ConversationId == conversation.Id && ids.Contains(row.TurnId))
            .ToDictionaryAsync(static row => row.TurnId, StringComparer.Ordinal, cancellationToken);
        IReadOnlyList<AgentRunActivityEntry> live = _feed.SnapshotForConversation(conversation.OrganizationId, conversation.Id);
        Dictionary<string, string> joined = rows.Values
            .Where(static row => row.ProposalSetId is not null)
            .ToDictionary(static row => row.TurnId, static row => row.ProposalSetId!, StringComparer.Ordinal);
        Dictionary<string, ReportProposalSetDto> sets = await _sets.ByTurnAsync(conversation.Id, ids, joined, cancellationToken);
        ReportFileNames names = await ReportFileNames.ForAsync(
            _userData,
            conversation.OrganizationId,
            conversation.SubjectId ?? string.Empty,
            [.. turns.SelectMany(turn => StepsOf(turn, live).Append(turn.AnswerMarkdown)), .. rows.Values.Select(static row => row.CitationsJson)],
            cancellationToken);

        return [.. turns.OrderBy(static turn => turn.Number).Select(turn =>
        {
            ReportAgentTurn? row = rows.GetValueOrDefault(turn.Id);
            List<string> steps = [.. StepsOf(turn, live).Select(names.Shown)];
            bool completed = turn.Status == AgentConversationTurnStatus.Completed;
            string status = StatusOf(turn);
            ReportAgentPlaceDto? place = row?.PlaceJson is string placeJson
                ? JsonSerializer.Deserialize<ReportAgentPlaceDto>(placeJson, JsonSerializerOptions.Web)
                : null;
            return new ReportAgentTurnDto
            {
                Id = turn.Id,
                Number = turn.Number,
                Message = turn.UserMessage,
                Place = place,
                Status = status,
                Reason = ReasonOf(status, turn.LimitReached, place),
                Answer = completed && turn.AnswerMarkdown is string answer ? names.Shown(answer) : null,
                Citations = completed && row?.CitationsJson is string citations ? CitationsOf(citations, names) : [],
                Step = steps.LastOrDefault(),
                Steps = steps,
                ProposalSet = turn.Status.IsInFlight() ? null : sets.GetValueOrDefault(turn.Id),
                CreatedAt = turn.CreatedAt,
                CompletedAt = turn.CompletedAt,
            };
        })];
    }

    /// <summary>The stored citations with their file names as the answer shows them, so a client still finds each citation's text in the answer. The link is the document and page id.</summary>
    private static List<ReportAgentCitationDto> CitationsOf(string json, ReportFileNames names)
    {
        return [.. (JsonSerializer.Deserialize<List<ReportAgentCitationDto>>(json, JsonSerializerOptions.Web) ?? [])
            .Select(citation => citation with { Text = names.Shown(citation.Text), Document = names.Shown(citation.Document) })];
    }

    private static string StatusOf(AgentConversationTurn turn)
    {
        return turn.Status switch
        {
            AgentConversationTurnStatus.Queued when turn.DispatchedAt is null => WAITING,
            AgentConversationTurnStatus.Queued or AgentConversationTurnStatus.Running => RUNNING,
            AgentConversationTurnStatus.Completed => COMPLETED,
            AgentConversationTurnStatus.Cancelled => CANCELLED,
            AgentConversationTurnStatus.Refused => REFUSED,
            _ when turn.LimitReached is not null => STOPPED_AT_CAP,
            _ => FAILED,
        };
    }

    private static string? ReasonOf(string status, AgentConversationTurnLimit? limit, ReportAgentPlaceDto? place)
    {
        return status switch
        {
            FAILED => FAILED_REASON,
            CANCELLED => CANCELLED_REASON,
            REFUSED when place?.ParagraphId is not null => REFUSED_ON_PARAGRAPH_REASON,
            REFUSED => REFUSED_REASON,
            STOPPED_AT_CAP when limit == AgentConversationTurnLimit.Time => STOPPED_AT_TIME_REASON,
            STOPPED_AT_CAP => STOPPED_AT_SPENDING_REASON,
            _ => null,
        };
    }

    /// <summary>The turn's steps so far while it runs, from the live feed, and all of them once it settled.</summary>
    private static List<string> StepsOf(AgentConversationTurn turn, IReadOnlyList<AgentRunActivityEntry> live)
    {
        AgentActivityDigest? digest = turn.Status.IsInFlight()
            ? live.LastOrDefault(entry => entry.Registration.Round == turn.Number)?.Digest
            : AgentActivityDigest.TryParse(turn.ActivityJson);
        return [.. (digest?.Beats ?? []).Select(static beat => beat.Label).Where(static label => !string.IsNullOrWhiteSpace(label))];
    }
}
