using System.Text.Json;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Common.Interfaces.Services.AgentRuntime.Activity;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Domain.UserData.Interfaces;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// A report conversation's turns as the API returns them: each with its sender, its place, how
/// it stands or ended with a plain reason and, for a stopped one, who stopped it, Inia's sanitised
/// answer and citations once it completed, and its steps: those so far while it runs, all of them
/// once it settled, with the newest as the step line.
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
    private readonly IUserDisplayNameResolver _names;
    private readonly IAgentRunActivityFeed _feed;

    public ReportAgentTurnViews(IUserDataUnitOfWork userData, IUserDisplayNameResolver names, IAgentRunActivityFeed feed)
    {
        _userData = userData;
        _names = names;
        _feed = feed;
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
        HashSet<string> stoppers = await StoppersInOrganizationAsync(conversation.OrganizationId, turns, cancellationToken);
        IReadOnlyDictionary<string, string> names = await _names.ResolveAsync(
            [.. turns.Select(static turn => turn.UserId), .. stoppers], cancellationToken);
        IReadOnlyList<AgentRunActivityEntry> live = _feed.SnapshotForConversation(conversation.OrganizationId, conversation.Id);

        return [.. turns.OrderBy(static turn => turn.Number).Select(turn =>
        {
            ReportAgentTurn? row = rows.GetValueOrDefault(turn.Id);
            List<string> steps = StepsOf(turn, live);
            bool completed = turn.Status == AgentConversationTurnStatus.Completed;
            string status = StatusOf(turn);
            ReportAgentPlaceDto? place = row?.PlaceJson is string placeJson
                ? JsonSerializer.Deserialize<ReportAgentPlaceDto>(placeJson, JsonSerializerOptions.Web)
                : null;
            return new ReportAgentTurnDto
            {
                Id = turn.Id,
                Number = turn.Number,
                SenderId = turn.UserId,
                SenderName = names.GetValueOrDefault(turn.UserId) ?? turn.UserId,
                Message = turn.UserMessage,
                Place = place,
                Status = status,
                Reason = ReasonOf(status, turn.LimitReached, place),
                StoppedBy = StoppedByOf(turn, stoppers) is string stopper ? names.GetValueOrDefault(stopper) : null,
                Answer = completed ? turn.AnswerMarkdown : null,
                Citations = completed && row?.CitationsJson is string citations
                    ? JsonSerializer.Deserialize<List<ReportAgentCitationDto>>(citations, JsonSerializerOptions.Web) ?? []
                    : [],
                Step = steps.LastOrDefault(),
                Steps = steps,
                CreatedAt = turn.CreatedAt,
                CompletedAt = turn.CompletedAt,
            };
        })];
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

    /// <summary>
    /// The users who stopped a turn and belong to the conversation's organization, so a name from
    /// another organization, such as a platform operator's, is never shown.
    /// </summary>
    private async Task<HashSet<string>> StoppersInOrganizationAsync(
        string organizationId,
        IReadOnlyList<AgentConversationTurn> turns,
        CancellationToken cancellationToken)
    {
        List<string> stopperIds = [.. turns.Select(static turn => turn.StoppedByUserId).OfType<string>().Distinct(StringComparer.Ordinal)];
        if (stopperIds.Count == 0)
        {
            return [];
        }

        List<string> members = await _userData.Repository<User>()
            .GetAll()
            .AsNoTracking()
            .Where(user => stopperIds.Contains(user.Id)
                && (user.OrganizationId == organizationId || user.UserOrganizations.Any(membership => membership.OrganizationId == organizationId)))
            .Select(static user => user.Id)
            .ToListAsync(cancellationToken);
        return [.. members];
    }

    /// <summary>
    /// The user who stopped a turn a stop request cancelled, when they belong to the organization.
    /// A turn cancelled any other way, such as by a restart, names nobody.
    /// </summary>
    private static string? StoppedByOf(AgentConversationTurn turn, HashSet<string> stoppers)
    {
        return turn.Status == AgentConversationTurnStatus.Cancelled
            && turn.Error == AgentConversationTurnErrors.CANCELLED
            && turn.StoppedByUserId is string stopper
            && stoppers.Contains(stopper)
                ? stopper
                : null;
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
