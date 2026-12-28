using IniaAi.AiConnection.Common;
using IniaAi.Common.Interfaces.Services;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Core.Services.TokenUsage;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.TokenUsage.Enums;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// The writes every path that settles a conversation turn shares: the runner, the turn's job,
/// cancel, startup recovery and the overdue sweep. A turn is settled only while it is still in
/// flight; a turn another party settled first keeps its verdict and only takes cost it was
/// missing, and only the cost the row did not already carry is billed, so two settlers of one
/// turn never bill it twice. Each write runs in a short-lived context of its own.
/// </summary>
public sealed class AgentConversationLedger
{
    private const string AGENT_RUNTIME_PROVIDER = "agent-runtime";
    private const int MAX_SETTLE_ATTEMPTS = 3;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IAgentConversationEvents _events;
    private readonly ILogger<AgentConversationLedger> _logger;
    private readonly IAgentRunExecutor? _executor;

    public AgentConversationLedger(
        IServiceScopeFactory scopeFactory,
        IAgentConversationEvents events,
        ILogger<AgentConversationLedger> logger,
        IAgentRunExecutor? executor = null)
    {
        _scopeFactory = scopeFactory;
        _events = events;
        _logger = logger;
        _executor = executor;
    }

    /// <summary>
    /// Records what the ended runs of a turn in flight cost in all, <paramref name="costUsd"/>, and
    /// that no counted run is named any more, in one statement: whoever settles the turn after this
    /// host died adds only a run started later. The cost is billed when the turn settles. Never
    /// throws: a record that fails leaves the ended run named, and recovery asks the runtime for it.
    /// </summary>
    public Task RecordRunsEndedAsync(string turnId, decimal costUsd)
    {
        return UpdateInFlightQuietlyAsync(
            turnId,
            setters => setters
                .SetProperty(static row => row.CostUsd, costUsd)
                .SetProperty(static row => row.RunExecutionId, (string?)null));
    }

    /// <summary>
    /// Keeps the settled answer of a round the turn goes on from, so a turn cut short later still
    /// answers. Never throws: a record that fails loses only that.
    /// </summary>
    public Task RecordRoundAnswerAsync(string turnId, string answer)
    {
        return UpdateInFlightQuietlyAsync(turnId, setters => setters.SetProperty(static row => row.AnswerMarkdown, answer));
    }

    private async Task UpdateInFlightQuietlyAsync(string turnId, Action<UpdateSettersBuilder<AgentConversationTurn>> setters)
    {
        try
        {
            using IServiceScope scope = _scopeFactory.CreateScope();
            _ = await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().Set<AgentConversationTurn>()
                .Where(row => row.Id == turnId
                    && (row.Status == AgentConversationTurnStatus.Queued || row.Status == AgentConversationTurnStatus.Running))
                .ExecuteUpdateAsync(setters, CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Recording the progress of conversation turn {TurnId} failed; the turn goes on", turnId);
        }
    }

    /// <summary>
    /// Writes the verdict while the turn is in flight, or only a higher cost onto a turn already
    /// settled. A turn in flight that holds the answer of a finished round completes with it when the
    /// verdict brings none, as a stop in a later round does. What the turn's row held while in flight was not billed yet, so settling bills it too.
    /// Retries on a concurrent write, which re-reads the row and applies the same rule.
    /// </summary>
    public async Task<AgentConversationSettlement> SettleAsync(string turnId, AgentConversationVerdict verdict)
    {
        for (int attempt = 1; ; attempt++)
        {
            using IServiceScope scope = _scopeFactory.CreateScope();
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

            AgentConversationTurn? turn = await context.Set<AgentConversationTurn>()
                .Include(static row => row.Conversation)
                .SingleOrDefaultAsync(row => row.Id == turnId, CancellationToken.None);
            if (turn is null)
            {
                return AgentConversationSettlement.Untouched;
            }

            bool settles = turn.Status.IsInFlight();
            decimal billedBefore = settles ? 0m : turn.CostUsd;
            DateTime now = DateTime.UtcNow;

            if (settles)
            {
                if (verdict.Status != AgentConversationTurnStatus.Completed && turn.AnswerMarkdown is string kept)
                {
                    verdict = verdict with { Status = AgentConversationTurnStatus.Completed, Answer = kept, Error = null, LimitReached = null };
                }

                if (turn.IsBetweenRuns())
                {
                    turn.RunExecutionId = AgentRunIds.ForConversationTurn(
                        turn.Conversation!.Purpose, turn.ConversationId, turn.Number, Math.Max(turn.RunCount, verdict.RunCount));
                }

                turn.Status = verdict.Status;
                turn.AnswerMarkdown = verdict.Answer;
                turn.Error = verdict.Error is { Length: > AgentConversationTurn.ERROR_MAX_LENGTH }
                    ? verdict.Error[..AgentConversationTurn.ERROR_MAX_LENGTH]
                    : verdict.Error;
                turn.CompletedAt = now;
                turn.ResumedSession = verdict.Resumed ?? turn.ResumedSession;
                turn.LimitReached = verdict.LimitReached;
                turn.Conversation!.LastActivityAt = now;
            }
            else if (verdict.CostUsd <= turn.CostUsd)
            {
                return new AgentConversationSettlement(false, 0m, turn, turn.Conversation);
            }

            turn.CostUsd = Math.Max(turn.CostUsd, verdict.CostUsd);
            turn.ActivityJson = verdict.ActivityJson ?? turn.ActivityJson;
            turn.RunCount = Math.Max(turn.RunCount, verdict.RunCount);

            try
            {
                _ = await context.SaveChangesAsync(CancellationToken.None);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MAX_SETTLE_ATTEMPTS)
            {
                continue;
            }

            if (settles && verdict.Status.IsUnanswered())
            {
                _logger.LogWarning(
                    AgentConversationLogEvents.TURN_FAILED + ": purpose {Purpose} conversation {ConversationId} turn {Turn} after {RunCount} runs",
                    turn.Conversation!.Purpose,
                    turn.ConversationId,
                    turn.Number,
                    turn.RunCount);
            }

            if (settles && verdict.Status != AgentConversationTurnStatus.Completed)
            {
                await UndoUnfinishedAsync(turn.Conversation!, turnId);
            }

            // A turn that settled earlier, such as one stopped at its deadline, can learn its full
            // cost later from the run's teardown; anyone showing the cost reads it again.
            if (settles || turn.CostUsd > billedBefore)
            {
                _events.Publish(Change(turn.Conversation!, turn));
            }

            return new AgentConversationSettlement(true, Math.Max(0m, turn.CostUsd - billedBefore), turn, turn.Conversation);
        }
    }

    /// <summary>
    /// Settles a turn whose run nobody is watching any more: cancels the run on the runtime, by
    /// its run id, or, for a dispatched turn that names none, by the id its next run would have
    /// started under, since the host can die after the runtime took that run and before it was
    /// recorded. A run the runtime does not know costs nothing. The turn settles as
    /// <paramref name="status"/> with <paramref name="error"/>, or with the answer it holds
    /// (<see cref="SettleAsync"/>), at what its ended runs and the teardown cost together, and that
    /// is billed. False when the turn had already settled.
    /// </summary>
    public async Task<bool> AbandonAsync(string turnId, AgentConversationTurnStatus status, string error)
    {
        (AgentConversationTurn Turn, AgentConversation Conversation)? loaded = await LoadAsync(turnId);
        if (loaded is not { } found || !found.Turn.Status.IsInFlight())
        {
            return false;
        }

        int nextRun = found.Turn.RunCount + 1;
        string? runId = found.Turn.RunExecutionId ?? (found.Turn.DispatchedAt is null
            ? null
            : AgentRunIds.ForConversationTurn(
                found.Conversation.Purpose, found.Conversation.Id, found.Turn.Number, nextRun));

        decimal cost = found.Turn.CostUsd;
        int runs = found.Turn.RunCount;
        if (runId is not null && _executor is not null)
        {
            AgentRunMonitor monitor = await _executor.AbandonQuietlyAsync(
                runId, new AgentRunTraceAnchor(found.Conversation.OrganizationId, BlockId: null));
            cost += monitor.EstimatedCostUsd;

            // The next run counts as one only when the runtime knew it; a dispatched turn's first always has.
            bool known = monitor.Status.IsTerminal() || monitor.EstimatedCostUsd > 0m;
            if (found.Turn.RunExecutionId is null && (known || nextRun == AgentRunIds.FIRST_PASS))
            {
                runs = nextRun;
            }
        }

        AgentConversationSettlement settled = await SettleAsync(
            turnId, new AgentConversationVerdict(status, null, cost, error) { RunCount = runs });

        if (settled.UnbilledUsd > 0m)
        {
            await RecordSpendAsync(
                found.Conversation,
                found.Turn,
                BillingOf(found.Conversation),
                settled.UnbilledUsd,
                runs,
                traceFiles: null);
        }

        return settled.Written;
    }

    /// <summary>
    /// Billed like a workflow run (<see cref="AgentRunBilling"/>), under the user who sent the
    /// turn: the turn's tokens priced from the pricing table, one record per model, and a spend
    /// record carrying only what no pricing row covered. <paramref name="spent"/> is the runtime's figure for the part of the turn this
    /// call bills. When <paramref name="wholeTurn"/> is false an earlier settle already billed part
    /// of the turn, so the tokens, which cover the whole turn, are recorded at zero cost and the
    /// runtime's figure for the rest is the bill. <paramref name="attempts"/>, when given, are the
    /// runs the turn bought: one whose trace pack was not collected is billed at the runtime's
    /// figure. Never throws.
    /// </summary>
    public async Task RecordSpendAsync(
        AgentConversation conversation,
        AgentConversationTurn turn,
        AgentConversationBilling? billing,
        decimal spent,
        int runs,
        IReadOnlyList<AgentRunTraceFile>? traceFiles,
        bool wholeTurn = true,
        IReadOnlyList<AgentRunAttempt>? attempts = null)
    {
        if (spent <= 0m && traceFiles is null)
        {
            return;
        }

        if (billing is null)
        {
            _logger.LogError(
                "Conversation {ConversationId} turn {Turn} spent {Spent} USD, but no consumer is registered for purpose "
                    + "{Purpose} to bill it under",
                conversation.Id,
                turn.Number,
                spent,
                conversation.Purpose);

            return;
        }

        try
        {
            using IServiceScope scope = _scopeFactory.CreateScope();
            ITokenUsageService usage = scope.ServiceProvider.GetRequiredService<ITokenUsageService>();

            var bill = new AgentRunBill(
                UsageRecord(conversation, turn, billing),
                Math.Max(1, runs),
                spent,
                AgentRunTraceTokens.Read(traceFiles),
                turn.ModelId,
                turn.Number,
                PriceTokens: wholeTurn,
                UncoveredRuntimeCostUsd: attempts is null ? 0m : AgentRunTraceTokens.UncoveredCostUsd(attempts, traceFiles));

            _ = await AgentRunBilling.RecordAsync(bill, usage, CancellationToken.None);
            _logger.LogInformation(
                AgentConversationLogEvents.TURN_SPEND + ": purpose {Purpose} conversation {ConversationId} turn {Turn} spent {SpentUsd} USD over {RunCount} runs",
                conversation.Purpose,
                conversation.Id,
                turn.Number,
                spent,
                Math.Max(1, runs));
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Recording the spend of conversation {ConversationId} turn {Turn} failed",
                conversation.Id,
                turn.Number);
        }
    }

    /// <summary>Lets the purpose's consumer undo what the unfinished turn left half done. Never throws.</summary>
    private async Task UndoUnfinishedAsync(AgentConversation conversation, string turnId)
    {
        try
        {
            using IServiceScope scope = _scopeFactory.CreateScope();
            if (ConsumerOf(scope, conversation) is { } consumer)
            {
                await consumer.TurnUnfinishedAsync(turnId, CancellationToken.None);
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Undoing what unfinished conversation turn {TurnId} left half done failed", turnId);
        }
    }

    /// <summary>The billing the purpose's consumer declares, or null when none is registered.</summary>
    public AgentConversationBilling? BillingOf(AgentConversation conversation)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        return ConsumerOf(scope, conversation)?.Billing(conversation);
    }

    private static IAgentConversationConsumer? ConsumerOf(IServiceScope scope, AgentConversation conversation)
    {
        return scope.ServiceProvider
            .GetServices<IAgentConversationConsumer>()
            .FirstOrDefault(candidate => candidate.Purpose == conversation.Purpose);
    }

    public static AgentConversationTurnChanged Change(AgentConversation conversation, AgentConversationTurn turn)
    {
        return new AgentConversationTurnChanged(
            conversation.OrganizationId, conversation.Purpose, conversation.Id, turn.Id, turn.Number, turn.Status);
    }

    private async Task<(AgentConversationTurn Turn, AgentConversation Conversation)?> LoadAsync(string turnId)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

        AgentConversationTurn? turn = await context.Set<AgentConversationTurn>()
            .AsNoTracking()
            .Include(static row => row.Conversation)
            .SingleOrDefaultAsync(row => row.Id == turnId, CancellationToken.None);

        return turn is null ? null : (turn, turn.Conversation!);
    }

    private static LlmUsageRecord UsageRecord(
        AgentConversation conversation,
        AgentConversationTurn turn,
        AgentConversationBilling billing)
    {
        return new LlmUsageRecord
        {
            OrganizationId = conversation.OrganizationId,
            UserId = turn.UserId,
            WorkflowTypeId = billing.WorkflowTypeId,
            WorkflowExecutionId = billing.WorkflowExecutionId,
            UsageType = billing.UsageType,
            ExecutionContext = billing.ExecutionContext,
            Provider = AGENT_RUNTIME_PROVIDER,
            Family = ModelIdNormalizer.GetFamily(turn.ModelId),
            ModelId = turn.ModelId,
            Components = [],
            Description = billing.Description,
        };
    }
}

/// <summary>How a turn ended, as a settler writes it.</summary>
public sealed record AgentConversationVerdict(
    AgentConversationTurnStatus Status,
    string? Answer,
    decimal CostUsd,
    string? Error)
{
    public string? ActivityJson { get; init; }

    public int RunCount { get; init; }

    public bool? Resumed { get; init; }

    /// <summary>The limit the run stopped at before it answered; null when it hit none.</summary>
    public AgentConversationTurnLimit? LimitReached { get; init; }
}

/// <param name="Written">Whether this settler wrote the row.</param>
/// <param name="UnbilledUsd">The cost this write added to the row, which the settler bills.</param>
public sealed record AgentConversationSettlement(
    bool Written,
    decimal UnbilledUsd,
    AgentConversationTurn? Turn,
    AgentConversation? Conversation)
{
    public static AgentConversationSettlement Untouched { get; } = new(false, 0m, null, null);
}
