using IniaAi.Common.Interfaces.Persistence;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Configuration.Platform;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// Ends idle conversations, deletes ended ones whole, and settles turns nobody is watching. Bundle
/// rows go before their bytes, and a failed byte delete is recorded and retried by the storage's
/// own retry, so nothing waits on it. The runs' evidence rows carry no foreign key to the
/// conversation, so they go by the run id prefix every turn's run shares. What a purpose's consumer
/// keeps elsewhere goes through the consumer. Retention covers every purpose; startup recovery and
/// the overdue sweep touch only the purposes the host serves (<see cref="AgentConversationHostPurposes"/>).
/// </summary>
public sealed class AgentConversationReaper : IAgentConversationReaper
{
    private const int MAX_CONVERSATIONS_PER_SWEEP = 200;
    private const int MAX_TURNS_PER_SWEEP = 500;
    private const int DEFAULT_RETENTION_DAYS = 7;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IFileStorageManager _storage;
    private readonly AgentHostIdentity _host;
    private readonly AgentConversationPolicies _policies;
    private readonly AgentConversationSettings _settings;
    private readonly ILogger<AgentConversationReaper> _logger;
    private readonly AgentConversationHostPurposes _served;

    public AgentConversationReaper(
        IServiceScopeFactory scopeFactory,
        IFileStorageManager storage,
        AgentHostIdentity host,
        AgentConversationPolicies policies,
        AgentConversationHostPurposes served,
        IOptions<AgentConversationSettings> settings,
        ILogger<AgentConversationReaper> logger)
    {
        _scopeFactory = scopeFactory;
        _storage = storage;
        _host = host;
        _policies = policies;
        _settings = settings.Value;
        _logger = logger;
        _served = served;
    }

    /// <summary>The most turns one sweep prunes for each purpose; a test lowers it to show the batching on a handful of turns.</summary>
    internal int TurnsPerSweep { get; set; } = MAX_TURNS_PER_SWEEP;

    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        await EndIdleAsync(cancellationToken);
        await PruneOldTurnsAsync(cancellationToken);
        int deleted = await DeleteEndedAsync(cancellationToken);
        await SweepLeftoversAsync(cancellationToken);
        return deleted;
    }

    public async Task<int> SettleOverdueTurnsAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        AgentConversationLedger ledger = scope.ServiceProvider.GetRequiredService<AgentConversationLedger>();
        IReadOnlyDictionary<string, AgentConversationPolicy> policies = _policies.All;

        var dispatched = await context.Set<AgentConversationTurn>()
            .AsNoTracking()
            .ServedBy(_served)
            .Where(static row => row.DispatchedAt != null
                && (row.Status == AgentConversationTurnStatus.Queued || row.Status == AgentConversationTurnStatus.Running))
            .Select(static row => new { row.Id, row.DispatchedAt, row.Conversation!.Purpose })
            .ToListAsync(cancellationToken);

        DateTime now = DateTime.UtcNow;
        TimeSpan margin = TimeSpan.FromMinutes(_settings.OverdueMarginMinutes);
        int settled = 0;

        foreach (var turn in dispatched)
        {
            if (!policies.TryGetValue(turn.Purpose, out AgentConversationPolicy? policy)
                || turn.DispatchedAt!.Value + policy.TurnDeadline + margin > now)
            {
                continue;
            }

            if (await ledger.AbandonAsync(turn.Id, AgentConversationTurnStatus.Failed, AgentConversationTurnErrors.OVERDUE))
            {
                settled++;
            }
        }

        if (settled > 0)
        {
            _logger.LogWarning("Settled {Count} agent conversation turn(s) still in flight past their deadline", settled);
        }

        return settled;
    }

    public async Task<int> AbandonInFlightTurnsAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        AgentConversationLedger ledger = scope.ServiceProvider.GetRequiredService<AgentConversationLedger>();

        string host = _host.InstanceId;
        List<string> mine = await context.Set<AgentConversationTurn>()
            .AsNoTracking()
            .ServedBy(_served)
            .Where(row => row.HostInstanceId == host
                && row.DispatchedAt != null
                && (row.Status == AgentConversationTurnStatus.Queued || row.Status == AgentConversationTurnStatus.Running))
            .Select(static row => row.Id)
            .ToListAsync(cancellationToken);

        int settled = 0;
        foreach (string turnId in mine)
        {
            if (await ledger.AbandonAsync(turnId, AgentConversationTurnStatus.Cancelled, AgentConversationTurnErrors.ABANDONED))
            {
                settled++;
            }
        }

        if (settled > 0)
        {
            _logger.LogWarning(
                "Settled {Count} agent conversation turn(s): host {Host} stopped while they were in flight",
                settled,
                host);
        }

        return settled;
    }

    /// <summary>
    /// One conditional update per purpose that ends idle conversations: the idle test and the
    /// no-turn-in-flight test are in the statement itself, so a conversation that took a message
    /// after the sweep looked is left live.
    /// </summary>
    private async Task EndIdleAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

        DateTime now = DateTime.UtcNow;
        foreach ((string purpose, AgentConversationPolicy? policy, DateTime idleBefore) in await LivePurposesAsync(context, now, cancellationToken))
        {
            if (policy is { EndsWhenIdle: false })
            {
                continue;
            }

            _ = await context.Set<AgentConversation>()
                .Where(row => row.Purpose == purpose
                    && row.EndedAt == null
                    && row.LastActivityAt < idleBefore
                    && !row.Turns.Any(turn => turn.Status == AgentConversationTurnStatus.Queued
                        || turn.Status == AgentConversationTurnStatus.Running))
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.EndedAt, now), cancellationToken);
        }
    }

    /// <summary>
    /// A conversation that stays in use keeps its rows, but a turn settled longer ago than the
    /// purpose's retention window loses its runs' evidence rows, its session bundles, the step
    /// labels it showed and whatever its consumer keeps of it: those hold what the agent read,
    /// such as a past report's outputs or names, and must not outlive the window because the
    /// conversation is still active. The answer stays: it is the conversation the user sees. A
    /// pruned turn is marked, so each sweep takes the oldest turns not yet pruned, a batch per
    /// purpose, and prunes each once.
    /// </summary>
    private async Task PruneOldTurnsAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        Dictionary<string, IAgentConversationConsumer> consumers = ConsumersOf(scope);

        DateTime now = DateTime.UtcNow;
        foreach ((string purpose, _, DateTime cutoff) in await LivePurposesAsync(context, now, cancellationToken))
        {
            var expired = await context.Set<AgentConversationTurn>()
                .AsNoTracking()
                .Where(row => row.Conversation!.Purpose == purpose
                    && row.Conversation.EndedAt == null
                    && row.PrunedAt == null
                    && row.CompletedAt < cutoff
                    && row.Status != AgentConversationTurnStatus.Queued
                    && row.Status != AgentConversationTurnStatus.Running)
                .OrderBy(static row => row.CompletedAt)
                .Take(TurnsPerSweep)
                .Select(static row => new { row.Id, row.ConversationId, row.Number, row.Conversation!.OrganizationId })
                .ToListAsync(cancellationToken);

            foreach (var conversation in expired.GroupBy(static row => (row.ConversationId, row.OrganizationId)))
            {
                string conversationId = conversation.Key.ConversationId;
                int newestExpired = conversation.Max(static row => row.Number);
                _ = await AgentRunSessionBundleStorage.ReleaseAsync(
                    context.Set<AgentRunSessionBundle>().Where(row => row.ConversationId == conversationId && row.Round <= newestExpired),
                    _storage,
                    _logger,
                    cancellationToken);

                List<string> turnIds = [.. conversation.Select(static row => row.Id)];
                if (consumers.TryGetValue(purpose, out IAgentConversationConsumer? consumer))
                {
                    await consumer.PruneTurnsAsync(turnIds, cancellationToken);
                }

                foreach (int number in conversation.Select(static row => row.Number))
                {
                    string firstPass = AgentRunIds.ForConversationTurn(purpose, conversationId, number, AgentRunIds.FIRST_PASS);
                    string laterPasses = firstPass + AgentRunIds.CONVERSATION_PASS_SEPARATOR;
                    _ = await context.Set<AgentRunTraceFile>()
                        .Where(row => row.OrganizationId == conversation.Key.OrganizationId
                            && row.BlockId == null
                            && (row.RunExecutionId == firstPass || row.RunExecutionId.StartsWith(laterPasses)))
                        .ExecuteDeleteAsync(cancellationToken);
                }

                _ = await context.Set<AgentConversationTurn>()
                    .Where(row => turnIds.Contains(row.Id))
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(row => row.ActivityJson, (string?)null).SetProperty(row => row.PrunedAt, now),
                        cancellationToken);
            }
        }
    }

    private static Dictionary<string, IAgentConversationConsumer> ConsumersOf(IServiceScope scope)
    {
        return scope.ServiceProvider.GetServices<IAgentConversationConsumer>()
            .GroupBy(static consumer => consumer.Purpose, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.Ordinal);
    }

    /// <summary>Lets each purpose's consumer drop what it kept for conversations that are gone.</summary>
    private async Task SweepLeftoversAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        foreach ((string purpose, IAgentConversationConsumer consumer) in ConsumersOf(scope))
        {
            try
            {
                await consumer.SweepLeftoversAsync(cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(exception, "The leftovers of deleted {Purpose} conversations could not be swept; the next sweep tries again", purpose);
            }
        }
    }

    /// <summary>
    /// Every purpose with a live conversation, with its policy (null when no consumer declares one)
    /// and the moment its retention window started.
    /// </summary>
    private async Task<List<(string Purpose, AgentConversationPolicy? Policy, DateTime Cutoff)>> LivePurposesAsync(
        UserDataDbContext context,
        DateTime now,
        CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, AgentConversationPolicy> policies = _policies.All;
        List<string> purposes = await context.Set<AgentConversation>()
            .Where(static row => row.EndedAt == null)
            .Select(static row => row.Purpose)
            .Distinct()
            .ToListAsync(cancellationToken);

        return [.. purposes.Select(purpose =>
        {
            AgentConversationPolicy? policy = policies.GetValueOrDefault(purpose);
            return (purpose, policy, now.AddDays(-Math.Max(1, policy?.RetentionDays ?? DEFAULT_RETENTION_DAYS)));
        })];
    }

    private async Task<int> DeleteEndedAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

        List<AgentConversation> ended = await context.Set<AgentConversation>()
            .AsNoTracking()
            .Where(static row => row.EndedAt != null
                && !row.Turns.Any(turn => turn.Status == AgentConversationTurnStatus.Queued
                    || turn.Status == AgentConversationTurnStatus.Running))
            .OrderBy(static row => row.EndedAt)
            .Take(MAX_CONVERSATIONS_PER_SWEEP)
            .ToListAsync(cancellationToken);

        Dictionary<string, IAgentConversationConsumer> consumers = ConsumersOf(scope);
        int deleted = 0;
        foreach (AgentConversation conversation in ended)
        {
            if (consumers.TryGetValue(conversation.Purpose, out IAgentConversationConsumer? consumer))
            {
                await ReleaseAsync(consumer, conversation, cancellationToken);
            }

            if (await DeleteAsync(context, conversation, cancellationToken))
            {
                deleted++;
            }
        }

        if (deleted > 0)
        {
            _logger.LogInformation("Deleted {Count} ended agent conversation(s)", deleted);
        }

        return deleted;
    }

    private async Task ReleaseAsync(IAgentConversationConsumer consumer, AgentConversation conversation, CancellationToken cancellationToken)
    {
        try
        {
            await consumer.ConversationDeletingAsync(conversation, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "What {Purpose} conversation {ConversationId} kept elsewhere could not be deleted; a later sweep takes it", conversation.Purpose, conversation.Id);
        }
    }

    private async Task<bool> DeleteAsync(
        UserDataDbContext context,
        AgentConversation conversation,
        CancellationToken cancellationToken)
    {
        _ = await AgentRunSessionBundleStorage.ReleaseAsync(
            context.Set<AgentRunSessionBundle>().Where(row => row.ConversationId == conversation.Id),
            _storage,
            _logger,
            cancellationToken);

        string prefix = AgentRunIds.ConversationRunPrefix(conversation.Purpose, conversation.Id);
        _ = await context.Set<AgentRunTraceFile>()
            .Where(row => row.OrganizationId == conversation.OrganizationId
                && row.BlockId == null
                && row.RunExecutionId.StartsWith(prefix))
            .ExecuteDeleteAsync(cancellationToken);

        int removed = await context.Set<AgentConversation>()
            .Where(row => row.Id == conversation.Id
                && row.EndedAt != null
                && !row.Turns.Any(turn => turn.Status == AgentConversationTurnStatus.Queued
                    || turn.Status == AgentConversationTurnStatus.Running))
            .ExecuteDeleteAsync(cancellationToken);

        return removed > 0;
    }
}
