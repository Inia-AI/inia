using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.TokenUsage.Enums;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.Common.AgentConversations;

/// <summary>
/// An organization's agent spend, which every agent conversation consumer counts its caps from:
/// what its settled turns cost, or the spend recorded under its usage type, since a UTC day or
/// month began, and its turns still waiting or running, which each count at the per-message
/// ceiling until they settle.
/// </summary>
public static class AgentSpend
{
    /// <summary>The cost the organization recorded under <paramref name="usageType"/> since <paramref name="sinceUtc"/>.</summary>
    public static async Task<decimal> SpentSinceAsync(
        IUserDataUnitOfWork userData,
        string organizationId,
        UsageType usageType,
        DateTime sinceUtc,
        CancellationToken cancellationToken)
    {
        return await userData.Repository<Domain.Entities.TokenUsage.TokenUsage>()
            .GetAll()
            .AsNoTracking()
            .Where(usage => usage.OrganizationId == organizationId
                && usage.UsageType == usageType
                && usage.CreatedAt >= sinceUtc)
            .SelectMany(static usage => usage.Components)
            .SumAsync(static component => (decimal?)component.Cost, cancellationToken) ?? 0m;
    }

    /// <summary>
    /// What the organization's turns of <paramref name="purpose"/> that settled since
    /// <paramref name="sinceUtc"/> cost, as the runtime reported it. The cost is written in the same
    /// save that ends the turn, so a turn leaves the waiting and running count and enters this sum
    /// at once.
    /// </summary>
    public static async Task<decimal> SettledSinceAsync(
        IUserDataUnitOfWork userData,
        string organizationId,
        string purpose,
        DateTime sinceUtc,
        CancellationToken cancellationToken)
    {
        return await userData.Repository<AgentConversationTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(turn => turn.CompletedAt >= sinceUtc
                && turn.Conversation!.OrganizationId == organizationId
                && turn.Conversation.Purpose == purpose)
            .SumAsync(static turn => (decimal?)turn.CostUsd, cancellationToken) ?? 0m;
    }

    /// <summary>The organization's turns of <paramref name="purpose"/> that wait or run.</summary>
    public static Task<int> TurnsInFlightAsync(
        IUserDataUnitOfWork userData,
        string organizationId,
        string purpose,
        CancellationToken cancellationToken)
    {
        return userData.Repository<AgentConversationTurn>()
            .GetAll()
            .AsNoTracking()
            .CountAsync(
                turn => (turn.Status == AgentConversationTurnStatus.Queued || turn.Status == AgentConversationTurnStatus.Running)
                    && turn.Conversation!.OrganizationId == organizationId
                    && turn.Conversation.Purpose == purpose,
                cancellationToken);
    }

    /// <summary>Midnight UTC of the day <paramref name="nowUtc"/> falls on.</summary>
    public static DateTime DayStart(DateTime nowUtc)
    {
        return DateOnly.FromDateTime(nowUtc).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    }
}
