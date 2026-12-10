using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// Ending conversations, in the caller's context and transaction: an ended conversation takes no
/// more messages and its waiting turns are cancelled. A turn already running finishes, and the
/// next retention sweep deletes the conversation whole.
/// </summary>
public static class AgentConversationEnding
{
    /// <summary>
    /// Ends each live conversation of the purpose about one of the subjects, for a consumer that
    /// deletes its subjects in bulk. Returns how many ended and the turns it cancelled, for the
    /// caller to publish once its work is saved.
    /// </summary>
    public static async Task<(int Ended, List<AgentConversationTurnChanged> Cancelled)> EndForSubjectsAsync(
        UserDataDbContext context,
        string organizationId,
        string purpose,
        IQueryable<string> subjectIds,
        CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        IQueryable<AgentConversation> live = context.Set<AgentConversation>()
            .Where(row => row.OrganizationId == organizationId
                && row.Purpose == purpose
                && row.EndedAt == null
                && row.SubjectId != null
                && subjectIds.Contains(row.SubjectId));

        List<AgentConversationTurnChanged> cancelled = await CancelWaitingTurnsAsync(context, live.Select(static row => row.Id), cancellationToken);
        int ended = await live.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.EndedAt, now), cancellationToken);
        return (ended, cancelled);
    }

    /// <summary>
    /// Cancels the turns of the conversations that wait for an earlier turn, as their conversation
    /// ended before they started. Returns the changes, for the caller to publish.
    /// </summary>
    public static async Task<List<AgentConversationTurnChanged>> CancelWaitingTurnsAsync(
        UserDataDbContext context,
        IQueryable<string> conversationIds,
        CancellationToken cancellationToken)
    {
        IQueryable<AgentConversationTurn> waiting = context.Set<AgentConversationTurn>()
            .Where(row => conversationIds.Contains(row.ConversationId)
                && row.Status == AgentConversationTurnStatus.Queued
                && row.DispatchedAt == null);

        List<AgentConversationTurnChanged> changes = await waiting
            .Select(static row => new AgentConversationTurnChanged(
                row.Conversation!.OrganizationId,
                row.Conversation.Purpose,
                row.ConversationId,
                row.Id,
                row.Number,
                AgentConversationTurnStatus.Cancelled))
            .ToListAsync(cancellationToken);
        if (changes.Count == 0)
        {
            return changes;
        }

        DateTime now = DateTime.UtcNow;
        _ = await waiting.ExecuteUpdateAsync(
            setters => setters
                .SetProperty(row => row.Status, AgentConversationTurnStatus.Cancelled)
                .SetProperty(row => row.Error, AgentConversationTurnErrors.CONVERSATION_ENDED)
                .SetProperty(row => row.CompletedAt, now),
            cancellationToken);

        return changes;
    }
}
