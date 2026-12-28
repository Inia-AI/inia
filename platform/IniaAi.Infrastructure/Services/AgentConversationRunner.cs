using System.Globalization;
using System.Text;
using System.Text.Json;
using ErrorOr;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Common.Interfaces.Services.AgentRuntime.Activity;
using IniaAi.Common.Resources;
using IniaAi.Configuration.Platform;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// The shared layer's conversation turn: one continuation run per message. A turn resumes the
/// previous turn's session when the request allows it, custody holds that turn's bundle and it
/// ran on the same model; otherwise it starts fresh with the transcript of the earlier turns in
/// its prompt, which is also the fallback the executor runs when a continuation fails to restore
/// at no spend. Every write to the turn row goes through the <see cref="AgentConversationLedger"/>
/// in short-lived contexts of its own, because a turn outlives any request scope.
/// </summary>
public sealed class AgentConversationRunner : IAgentConversationRunner
{
    private const string TRANSCRIPT_RESOURCE = "agent-conversation-transcript.md";
    private const string EXCHANGE_RESOURCE = "agent-conversation-exchange.md";
    private const string EXCHANGES_SLOT = "{exchanges}";
    private const string MESSAGE_SLOT = "{message}";
    private const string USER_SLOT = "{user}";
    private const string ANSWER_SLOT = "{answer}";
    private const string NO_ANSWER_TEXT = "(no answer)";
    private const string GENERIC_FAILURE_ERROR = "The agent could not finish this message ({0}).";
    private const string NO_ANSWER_ERROR = "The agent finished without an answer.";
    private const string MACHINERY_ERROR = "The agent could not be reached ({0}).";
    private const string AGENT_UNAVAILABLE_ERROR = "The agent is not available on this deployment.";
    private const string ROUND_SEPARATOR = "\n\n---\n\n";

    /// <summary>How long the last review of a stopped turn, or the undo of its lost round, may take: a workbook's final recalculation is the slowest part.</summary>
    private static readonly TimeSpan _lastReviewLimit = TimeSpan.FromMinutes(2);

    /// <summary>The least budget and time worth starting a further round, or a retry of one, with.</summary>
    private static readonly AgentRunPassFloor _roundFloor = new(MinBudgetUsd: 0.05m, MinDeadline: TimeSpan.FromMinutes(1));

    private static readonly JsonSerializerOptions _activityJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<string> _transcriptTemplate = new(() => ReadResource(TRANSCRIPT_RESOURCE));
    private static readonly Lazy<string> _exchangeTemplate = new(() => ReadResource(EXCHANGE_RESOURCE));

    private readonly IAgentRunExecutor _executor;
    private readonly IAgentRunSessionBundleCustodian _custodian;
    private readonly IAgentRunSessionBundleReaper _bundleReaper;
    private readonly AgentConversationLedger _ledger;
    private readonly IAgentConversationEvents _events;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AgentRuntimeSettings _settings;
    private readonly ILogger<AgentConversationRunner> _logger;
    private readonly IAgentRunLimitsProvider? _limits;
    private readonly IPlatformMcpTokens? _mcpTokens;

    public AgentConversationRunner(
        IAgentRunExecutor executor,
        IAgentRunSessionBundleCustodian custodian,
        IAgentRunSessionBundleReaper bundleReaper,
        AgentConversationLedger ledger,
        IAgentConversationEvents events,
        IServiceScopeFactory scopeFactory,
        IOptions<AgentRuntimeSettings> settings,
        ILogger<AgentConversationRunner> logger,
        IAgentRunLimitsProvider? limits = null,
        IPlatformMcpTokens? mcpTokens = null)
    {
        _executor = executor;
        _custodian = custodian;
        _bundleReaper = bundleReaper;
        _ledger = ledger;
        _events = events;
        _scopeFactory = scopeFactory;
        _settings = settings.Value;
        _logger = logger;
        _limits = limits;
        _mcpTokens = mcpTokens;
    }

    public async Task<AgentConversationTurnOutcome> RunTurnAsync(
        AgentConversationTurnRequest request,
        CancellationToken cancellationToken)
    {
        var attempts = new List<AgentRunAttempt>();
        AgentConversationTurn? turn = null;
        AgentConversation? conversation = null;

        try
        {
            (turn, conversation, List<Exchange> earlier) = await LoadAsync(request.TurnId, cancellationToken);

            if (!turn.Status.IsInFlight())
            {
                return OutcomeOf(turn);
            }

            return await RunAsync(request with { Limits = Clamped(request.Limits) }, turn, conversation, earlier, attempts, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = await SettleFaultAsync(
                request, turn, conversation, attempts, AgentConversationTurnStatus.Cancelled, AgentConversationTurnErrors.CANCELLED);
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Conversation turn {TurnId} failed outside its run", request.TurnId);
            AgentConversationTurn? settled = await SettleFaultAsync(
                request, turn, conversation, attempts, AgentConversationTurnStatus.Failed, AgentConversationTurnErrors.INTERNAL_FAILURE);

            return settled is null
                ? new AgentConversationTurnOutcome(
                    AgentConversationTurnStatus.Failed, null, attempts.TotalCostUsd(), AgentConversationTurnErrors.INTERNAL_FAILURE, ResumedSession: false)
                : OutcomeOf(settled);
        }
    }

    private async Task<AgentConversationTurnOutcome> RunAsync(
        AgentConversationTurnRequest request,
        AgentConversationTurn turn,
        AgentConversation conversation,
        List<Exchange> earlier,
        List<AgentRunAttempt> attempts,
        CancellationToken cancellationToken)
    {
        AgentRunContinuation? continuation = request.ResumeSession
            ? await PlanContinuationAsync(conversation, turn, cancellationToken)
            : null;
        string freshPrompt = WithTranscript(earlier, request.Prompt);
        string prompt = continuation is null ? freshPrompt : request.Prompt;
        bool continuedFirstRound = continuation is not null;
        PlatformMcpAccess? platform = PlatformAccessFor(request, turn, conversation);
        var clock = new TurnClock();
        IReadOnlyList<AgentRunDocument> extraDocuments = [];

        var bought = new List<AgentRunAttempt>();
        var traceFiles = new List<AgentRunTraceFile>();
        bool collected = false;
        RoundOutcome? settledRound = null;
        bool resumed = false;

        // A stop after a round completed keeps that round's answer, wherever the stop is handled:
        // on this host it cancels the token, from another host it ends the next round's run
        // Cancelled, and between rounds it is read before the next round starts.
        bool stopped = false;
        AgentConversationRound? unreviewed = null;
        bool laterRoundLost = false;
        try
        {
            for (int round = 1; ; round++)
            {
                RunBudget budget = Remaining(request, bought, clock.StartedAt);
                RoundOutcome outcome = await RunRoundAsync(
                    request,
                    turn,
                    conversation,
                    new RoundPlan(prompt, continuation, continuation is null ? null : freshPrompt, bought.Count, request.ResumeSession, extraDocuments),
                    platform,
                    budget,
                    clock,
                    attempts,
                    cancellationToken);

                bought.AddRange(outcome.Attempts);
                if (outcome.TraceFiles is not null)
                {
                    traceFiles.AddRange(outcome.TraceFiles);
                    collected = true;
                }

                if (round == 1)
                {
                    resumed = continuedFirstRound && outcome.Attempts.Count > 0 && !outcome.Attempts.Any(static a => a.RanContinuationFallback);
                }

                if (outcome.Status != AgentConversationTurnStatus.Completed)
                {
                    if ((outcome.Status.IsUnanswered() || outcome.Status == AgentConversationTurnStatus.Cancelled)
                        && settledRound is { Status: AgentConversationTurnStatus.Completed })
                    {
                        _logger.LogWarning(
                            "Conversation {ConversationId} turn {Turn} round {Round} ended {Status} ({Error}); the turn keeps the previous round's answer",
                            conversation.Id, turn.Number, round, outcome.Status, outcome.Error);
                        laterRoundLost = true;
                    }
                    else
                    {
                        settledRound = outcome;
                    }

                    break;
                }

                settledRound = outcome;
                if (request.ReviewRound is null)
                {
                    break;
                }

                RunBudget left = Remaining(request, bought, clock.StartedAt);
                bool lastRound = round >= request.MaxRounds || left.Exhausted;
                unreviewed = new AgentConversationRound(round, lastRound, outcome.Answer!, OutFilesOf(outcome.TraceFiles));
                AgentConversationRoundReview review = await request.ReviewRound(unreviewed, cancellationToken);
                unreviewed = null;
                if (review.ContinueWith is null || lastRound)
                {
                    break;
                }

                if (await StopRequestedAsync(turn.Id, cancellationToken))
                {
                    _logger.LogInformation(
                        "Conversation {ConversationId} turn {Turn} was stopped after round {Round}; no further round starts",
                        conversation.Id, turn.Number, round);
                    break;
                }

                if (!review.AnswerIsInterim)
                {
                    string roundAnswer = await SettledAnswerAsync(request, outcome.Answer!, cancellationToken);
                    settledRound = settledRound with { SettledAnswer = roundAnswer };
                    await _ledger.RecordRoundAnswerAsync(turn.Id, roundAnswer);
                }

                freshPrompt = WithTranscript(earlier, request.Prompt + ROUND_SEPARATOR + review.ContinueWith);
                extraDocuments = review.Documents;
                continuation = request.ResumeSession
                    ? await PlanRoundContinuationAsync(conversation, turn, bought[^1].ExecutionId, cancellationToken)
                    : null;
                prompt = continuation is null ? freshPrompt : review.ContinueWith;
                _logger.LogInformation(
                    "Conversation {ConversationId} turn {Turn} goes on to round {Round} at the consumer's request ({Mode})",
                    conversation.Id, turn.Number, round + 1, continuation is null ? "fresh" : "continued");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && settledRound is { Status: AgentConversationTurnStatus.Completed })
        {
            stopped = true;
            laterRoundLost = unreviewed is null;
            bought.Clear();
            bought.AddRange(attempts);
            _logger.LogInformation(
                "Conversation {ConversationId} turn {Turn} was stopped during a later round; the turn keeps the previous round's answer",
                conversation.Id, turn.Number);
        }

        if (settledRound is { Status: AgentConversationTurnStatus.Completed } && request.ReturnToReviewed is not null)
        {
            await MatchTheLastReviewAsync(request, unreviewed, laterRoundLost);
        }

        decimal cost = bought.TotalCostUsd();
        (AgentConversationTurnStatus status, string? answer, string? error) = (settledRound!.Status, settledRound.Answer, settledRound.Error);
        if (status == AgentConversationTurnStatus.Completed && answer is not null)
        {
            answer = settledRound.SettledAnswer
                ?? await SettledAnswerAsync(request, answer, stopped ? CancellationToken.None : cancellationToken);
        }

        IReadOnlyList<AgentRunTraceFile>? allTraceFiles = collected ? traceFiles : null;

        AgentConversationSettlement settled = await _ledger.SettleAsync(
            turn.Id,
            new AgentConversationVerdict(status, answer, cost, error)
            {
                ActivityJson = ActivityJsonOf(allTraceFiles, request.LiveActivity?.Projection),
                RunCount = bought.Count,
                Resumed = resumed,
                LimitReached = settledRound.LimitReached,
            });
        await _ledger.RecordSpendAsync(
            conversation,
            turn,
            _ledger.BillingOf(conversation),
            settled.UnbilledUsd,
            bought.Count,
            settled.Written ? allTraceFiles : null,
            wholeTurn: settled.UnbilledUsd >= cost,
            attempts: bought);

        if (status == AgentConversationTurnStatus.Completed && request.ResumeSession)
        {
            await _bundleReaper.ReleaseConversationBeforeAsync(conversation.Id, turn.Number);
        }

        AgentConversationTurn final = settled.Turn ?? turn;

        return final.Status == status
            ? new AgentConversationTurnOutcome(status, answer, cost, error, resumed)
            : OutcomeOf(final);
    }

    private static AgentConversationTurnOutcome OutcomeOf(AgentConversationTurn turn)
    {
        return new AgentConversationTurnOutcome(turn.Status, turn.AnswerMarkdown, turn.CostUsd, turn.Error, turn.ResumedSession);
    }

    /// <summary>The answer as the turn keeps it, after the consumer's last look.</summary>
    private static async Task<string> SettledAnswerAsync(AgentConversationTurnRequest request, string answer, CancellationToken cancellationToken)
    {
        return request.SettleAnswer is null ? answer : await request.SettleAnswer(answer, cancellationToken);
    }

    /// <summary>
    /// Makes the consumer's state match a finished review of the round whose answer the turn keeps:
    /// reviews that round when a stop interrupted its review, or undoes a later round that was lost.
    /// A stop does not cut it short, so it has its own time limit.
    /// </summary>
    private static async Task MatchTheLastReviewAsync(AgentConversationTurnRequest request, AgentConversationRound? unreviewed, bool laterRoundLost)
    {
        using var limit = new CancellationTokenSource(_lastReviewLimit);
        if (unreviewed is not null)
        {
            _ = await request.ReviewRound!(unreviewed with { IsLastRound = true }, limit.Token);
        }
        else if (laterRoundLost)
        {
            await request.ReturnToReviewed!(limit.Token);
        }
    }

    /// <summary>One round's run: the executor's whole lifecycle, read into the turn's vocabulary.</summary>
    private async Task<RoundOutcome> RunRoundAsync(
        AgentConversationTurnRequest request,
        AgentConversationTurn turn,
        AgentConversation conversation,
        RoundPlan plan,
        PlatformMcpAccess? platform,
        RunBudget budget,
        TurnClock clock,
        List<AgentRunAttempt> attempts,
        CancellationToken cancellationToken)
    {
        int passOffset = plan.RunsBought;
        AgentRunStartRequest startRequest = new(
            AgentRunIds.ForConversationTurn(conversation.Purpose, conversation.Id, turn.Number, passOffset + AgentRunIds.FIRST_PASS),
            plan.Prompt,
            RunToken: platform?.Token)
        {
            McpServerUrl = platform?.ServerUrl,
            Documents = [.. request.Documents, .. plan.ExtraDocuments],
            SkillFiles = request.SkillFiles,
            Model = turn.ModelId,
            Effort = request.Limits?.Effort ?? conversation.Effort,
            SystemPrompt = request.SystemPrompt,
            DeadlineMs = budget.DeadlineMs,
            MaxBudgetUsd = budget.MaxBudgetUsd,
            MaxTurns = request.Limits?.MaxTurns,
            Continuation = plan.Continuation,
            AdmissionClass = _settings.SendAdmissionClass ? AgentRunAdmissionClass.Chat : null,
        };

        var options = new AgentRunExecutionOptions(
            PollDeadline(budget.DeadlineMs),
            AgentRunActivityRegistration.ForConversation(
                startRequest.ExecutionId, conversation.OrganizationId, conversation.Purpose, conversation.Id, turn.Number))
        {
            AdmissionPatience = request.Limits?.AdmissionPatience ?? TimeSpan.Zero,
            MaxPasses = _settings.MaxRunPasses,
            SharedLimitsFloor = _roundFloor with { ClockStarted = clock.StartedAt is not null },
            PollErrorTolerance = _settings.PollErrorTolerance,
            ExecutionIdForPass = pass => AgentRunIds.ForConversationTurn(
                conversation.Purpose, conversation.Id, turn.Number, passOffset + pass),
            TraceAnchor = new AgentRunTraceAnchor(conversation.OrganizationId, BlockId: null),
            SessionBundleAnchor = plan.KeepBundle
                ? AgentRunSessionBundleAnchor.ForConversation(conversation.OrganizationId, conversation.Id, turn.Number)
                : null,
            ContinuationFallbackPrompt = plan.FallbackPrompt,
            OnAttempt = attempts.Add,
            OnPassEnded = () => _ledger.RecordRunsEndedAsync(turn.Id, attempts.TotalCostUsd()),
            LiveActivity = request.LiveActivity,
            OnRunStarted = async (started, token) =>
            {
                clock.StartedAt ??= DateTime.UtcNow;
                await MarkRunningAsync(
                    turn.Id,
                    started with { Pass = passOffset + started.Pass },
                    attempts.TotalCostUsd(),
                    passOffset == 0 ? plan.Continuation is not null && !started.RanContinuationFallback : null,
                    token);

                // Read after the run is recorded: a stop written before found no run to cancel, and
                // one written later finds this one.
                if (await StopRequestedAsync(turn.Id, token))
                {
                    _logger.LogInformation(
                        "Conversation {ConversationId} turn {Turn} was stopped while run {ExecutionId} was starting; cancelling it",
                        conversation.Id, turn.Number, started.ExecutionId);
                    await _executor.CancelQuietlyAsync(started.ExecutionId);
                }
            },
        };

        ErrorOr<AgentRunConclusion> concluded = await _executor.ExecuteAsync(startRequest, options, cancellationToken);

        IReadOnlyList<AgentRunAttempt> ledger = concluded.IsError
            ? AgentRunAttempts.Of(concluded.FirstError)
            : concluded.Value.Attempts;
        IReadOnlyList<AgentRunTraceFile>? traceFiles = concluded.IsError
            ? AgentRunAttempts.TraceFilesOf(concluded.FirstError)
            : concluded.Value.TraceFiles;

        (AgentConversationTurnStatus status, string? answer, string? error) = concluded.IsError
            ? (AgentConversationTurnStatus.Failed, null, MachineryErrorOf(concluded.FirstError))
            : Read(concluded.Value.Monitor);

        return new RoundOutcome(status, answer, error, ledger, traceFiles)
        {
            LimitReached = concluded.IsError ? null : LimitReached(concluded.Value.Monitor),
        };
    }

    /// <summary>
    /// The platform's MCP server and the one token every round of the turn carries to it, when the
    /// turn may call platform tools and the deployment names the server. The token lives until the
    /// turn's deadline plus five minutes (<see cref="PlatformMcpToken.LifetimeFor"/>).
    /// </summary>
    private PlatformMcpAccess? PlatformAccessFor(AgentConversationTurnRequest request, AgentConversationTurn turn, AgentConversation conversation)
    {
        if (!request.PlatformTools || _mcpTokens?.ServerUrl is not string serverUrl)
        {
            return null;
        }

        string executionId = conversation.SubjectId
            ?? throw new InvalidOperationException($"Conversation '{conversation.Id}' names no run, so its turn cannot be offered platform tools");
        string token = _mcpTokens.Mint(
            new PlatformMcpTokenSubject(turn.UserId, executionId, conversation.Id, turn.Id, conversation.Purpose),
            PlatformMcpToken.LifetimeFor(request.Limits?.TurnDeadline));
        return new PlatformMcpAccess(serverUrl, token);
    }

    private static string MachineryErrorOf(Error error)
    {
        return error.Code == AgentRunAdmissionErrors.CHAT_DISABLED
            ? AGENT_UNAVAILABLE_ERROR
            : string.Format(CultureInfo.InvariantCulture, MACHINERY_ERROR, error.Code);
    }

    /// <summary>
    /// The message's limits held under the runtime's published ceilings, so a deployment with a
    /// lower ceiling never sees a refused start.
    /// </summary>
    private AgentMessageLimits? Clamped(AgentMessageLimits? limits)
    {
        if (limits is null || _limits?.Enforceable is not AgentRunLimits ceilings)
        {
            return limits;
        }

        return limits with
        {
            MaxBudgetUsd = Math.Min(limits.MaxBudgetUsd, ceilings.MaxBudgetUsd.Ceiling),
            Deadline = TimeSpan.FromMilliseconds(Math.Min(limits.Deadline.TotalMilliseconds, (double)ceilings.DeadlineMs.Ceiling)),
            MaxTurns = limits.MaxTurns is int turns ? Math.Min(turns, (int)ceilings.MaxTurns.Ceiling) : null,
        };
    }

    /// <summary>What is left of the turn's budget and deadline once the runs so far are paid for.</summary>
    /// <remarks>The clock starts with the turn's first run, so its first wait for a slot is not counted and every later one is.</remarks>
    private static RunBudget Remaining(AgentConversationTurnRequest request, List<AgentRunAttempt> bought, DateTime? startedAt)
    {
        decimal? budget = request.Limits is { } limits ? limits.MaxBudgetUsd - bought.TotalCostUsd() : null;
        long elapsedMs = startedAt is DateTime started ? (long)(DateTime.UtcNow - started).TotalMilliseconds : 0;
        long? deadline = request.Limits is { } declared ? (long)declared.Deadline.TotalMilliseconds - elapsedMs : null;

        return new RunBudget(budget, deadline);
    }

    /// <summary>
    /// The next round resumes the session the round before it left: the bundle custody holds for
    /// this turn, and only when it is that run's. Anything else starts the round fresh.
    /// </summary>
    private async Task<AgentRunContinuation?> PlanRoundContinuationAsync(
        AgentConversation conversation,
        AgentConversationTurn turn,
        string lastExecutionId,
        CancellationToken cancellationToken)
    {
        AgentRunSessionBundle? held = await _custodian.ResolveNewestForConversationAsync(
            conversation.OrganizationId, conversation.Id, cancellationToken);

        if (held is null || held.Round != turn.Number || held.RunExecutionId != lastExecutionId)
        {
            _logger.LogInformation(
                "Conversation {ConversationId} turn {Turn}: the last round left no session bundle to continue",
                conversation.Id, turn.Number);

            return null;
        }

        return await ContinuationFromAsync(conversation, turn, held, cancellationToken);
    }

    private static IReadOnlyList<AgentRunRecarriedFile> OutFilesOf(IReadOnlyList<AgentRunTraceFile>? traceFiles)
    {
        if (traceFiles is null)
        {
            return [];
        }

        int lastAttempt = traceFiles.Count == 0 ? 0 : traceFiles.Max(static file => file.Attempt);
        string? lastRun = traceFiles.LastOrDefault(file => file.Attempt == lastAttempt)?.RunExecutionId;

        return AgentRunContinuationBuilder.OutFilesOf(traceFiles, lastRun, lastAttempt);
    }

    private sealed record RoundPlan(
        string Prompt,
        AgentRunContinuation? Continuation,
        string? FallbackPrompt,
        int RunsBought,
        bool KeepBundle,
        IReadOnlyList<AgentRunDocument> ExtraDocuments);

    private sealed record Exchange(string UserMessage, string? AnswerMarkdown);

    private sealed record PlatformMcpAccess(string ServerUrl, string Token);

    /// <summary>When the turn's first run started; null until then.</summary>
    private sealed class TurnClock
    {
        public DateTime? StartedAt { get; set; }
    }

    private sealed record RunBudget(decimal? MaxBudgetUsd, long? DeadlineMs)
    {
        public bool Exhausted => MaxBudgetUsd < _roundFloor.MinBudgetUsd || DeadlineMs < _roundFloor.MinDeadline.TotalMilliseconds;
    }

    private sealed record RoundOutcome(
        AgentConversationTurnStatus Status,
        string? Answer,
        string? Error,
        IReadOnlyList<AgentRunAttempt> Attempts,
        IReadOnlyList<AgentRunTraceFile>? TraceFiles)
    {
        public AgentConversationTurnLimit? LimitReached { get; init; }

        /// <summary>The answer after the consumer's last look; null until the round's answer is settled.</summary>
        public string? SettledAnswer { get; init; }
    }

    /// <summary>
    /// The settle of a turn the runner could not finish normally: the spend its attempts reported
    /// so far is the turn's cost, and the answer of a finished round is kept when the turn holds one.
    /// Returns the settled turn, or null when settling failed too. Never throws, because it runs on
    /// the way out of a fault.
    /// </summary>
    private async Task<AgentConversationTurn?> SettleFaultAsync(
        AgentConversationTurnRequest request,
        AgentConversationTurn? turn,
        AgentConversation? conversation,
        List<AgentRunAttempt> attempts,
        AgentConversationTurnStatus status,
        string error)
    {
        decimal spent = attempts.TotalCostUsd();

        try
        {
            AgentConversationSettlement settled = await _ledger.SettleAsync(
                request.TurnId,
                new AgentConversationVerdict(status, null, spent, error) { RunCount = attempts.Count });

            AgentConversation? owner = conversation ?? settled.Conversation;
            AgentConversationTurn? row = turn ?? settled.Turn;
            if (owner is not null && row is not null)
            {
                await _ledger.RecordSpendAsync(
                    owner, row, _ledger.BillingOf(owner), settled.UnbilledUsd, attempts.Count, traceFiles: null);
            }

            return settled.Turn;
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Settling conversation turn {TurnId} as {Status} failed; the overdue sweep settles it later",
                request.TurnId,
                status);

            return null;
        }
    }

    private async Task<(AgentConversationTurn Turn, AgentConversation Conversation, List<Exchange> Earlier)> LoadAsync(
        string turnId,
        CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

        AgentConversationTurn turn = await context.Set<AgentConversationTurn>()
            .AsNoTracking()
            .Include(static row => row.Conversation)
            .SingleOrDefaultAsync(row => row.Id == turnId, cancellationToken)
            ?? throw new InvalidOperationException($"Conversation turn '{turnId}' does not exist");

        List<Exchange> earlier = await context.Set<AgentConversationTurn>()
            .AsNoTracking()
            .Where(row => row.ConversationId == turn.ConversationId
                && row.Number < turn.Number
                && row.Status == AgentConversationTurnStatus.Completed)
            .OrderBy(static row => row.Number)
            .Select(static row => new Exchange(row.UserMessage, row.AnswerMarkdown))
            .ToListAsync(cancellationToken);

        return (turn, turn.Conversation!, earlier);
    }

    /// <summary>
    /// A conversation resumes only from the turn just before this one: an older bundle would
    /// wake the agent without the latest exchange, and the transcript is the honest fallback.
    /// Every other reason the bundle cannot be used falls back the same way.
    /// </summary>
    private async Task<AgentRunContinuation?> PlanContinuationAsync(
        AgentConversation conversation,
        AgentConversationTurn turn,
        CancellationToken cancellationToken)
    {
        if (turn.Number <= 1)
        {
            return null;
        }

        AgentRunSessionBundle? held = await _custodian.ResolveNewestForConversationAsync(
            conversation.OrganizationId, conversation.Id, cancellationToken);

        string? reason = held switch
        {
            null => "no earlier turn left a session bundle",
            _ when held.Round != turn.Number - 1 => $"the newest bundle is from turn {held.Round}, not the previous turn",
            _ => AgentRunContinuationBuilder.DescribeBundleProblem(held, turn.ModelId),
        };

        if (reason is not null)
        {
            _logger.LogInformation(
                "Conversation {ConversationId} turn {Turn} starts fresh with the transcript: {Reason}",
                conversation.Id, turn.Number, reason);

            return null;
        }

        return await ContinuationFromAsync(conversation, turn, held!, cancellationToken);
    }

    /// <summary>
    /// A continuation from a held bundle, its run's out/ files re-carried; null when those files
    /// cannot be re-carried or the bundle cannot be read back.
    /// </summary>
    private async Task<AgentRunContinuation?> ContinuationFromAsync(
        AgentConversation conversation,
        AgentConversationTurn turn,
        AgentRunSessionBundle held,
        CancellationToken cancellationToken)
    {
        List<AgentRunRecarriedFile> outFiles = await OutFilesOfAsync(held, cancellationToken);
        (AgentRunContinuation? continuation, string? problem) =
            await AgentRunContinuationBuilder.BuildAsync(held, outFiles, _custodian, cancellationToken);
        if (continuation is null)
        {
            _logger.LogInformation(
                "Conversation {ConversationId} turn {Turn} starts fresh: {Problem}",
                conversation.Id, turn.Number, problem);
        }

        return continuation;
    }

    /// <summary>
    /// True when the analyst stopped the turn. A stop handled on another host cancels only the run
    /// it knows of, which may be a round that already ended, so the next round reads the stop here.
    /// </summary>
    private async Task<bool> StopRequestedAsync(string turnId, CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

        return await context.Set<AgentConversationTurn>()
            .AsNoTracking()
            .AnyAsync(row => row.Id == turnId && row.StopRequestedAt != null, cancellationToken);
    }

    private async Task<List<AgentRunRecarriedFile>> OutFilesOfAsync(
        AgentRunSessionBundle held,
        CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

        List<AgentRunTraceFile> rows = await context.Set<AgentRunTraceFile>()
            .AsNoTracking()
            .Where(row => row.RunExecutionId == held.RunExecutionId
                && row.Attempt == held.Attempt
                && row.Path.StartsWith(AgentRunFilePaths.ARTIFACT_PREFIX))
            .ToListAsync(cancellationToken);

        return AgentRunContinuationBuilder.OutFilesOf(rows, held.RunExecutionId, held.Attempt);
    }

    /// <summary>
    /// Moves the turn to Running only while it is still in flight: a turn another party settled
    /// meanwhile stays settled. A later round's run leaves the resumed flag as its first round set it.
    /// </summary>
    private async Task MarkRunningAsync(
        string turnId,
        AgentRunStarted started,
        decimal endedRunsCostUsd,
        bool? resumed,
        CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

        AgentConversationTurn turn = await context.Set<AgentConversationTurn>()
            .Include(static row => row.Conversation)
            .SingleAsync(row => row.Id == turnId, cancellationToken);
        if (!turn.Status.IsInFlight())
        {
            return;
        }

        bool announce = turn.Status != AgentConversationTurnStatus.Running;
        turn.Status = AgentConversationTurnStatus.Running;
        turn.RunExecutionId = started.ExecutionId;
        turn.RunCount = started.Pass;
        turn.CostUsd = endedRunsCostUsd;
        if (resumed is bool continued)
        {
            turn.ResumedSession = continued;
        }

        turn.StartedAt ??= DateTime.UtcNow;

        try
        {
            _ = await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return;
        }

        if (announce)
        {
            _events.Publish(AgentConversationLedger.Change(turn.Conversation!, turn));
        }
    }

    private TimeSpan PollDeadline(long? deadlineMs)
    {
        return deadlineMs is long declared
            ? TimeSpan.FromMilliseconds(declared) + TimeSpan.FromSeconds(_settings.RunDeadlineMarginSeconds)
            : TimeSpan.FromMinutes(_settings.MaxPollDeadlineMinutes);
    }

    private static (AgentConversationTurnStatus Status, string? Answer, string? Error) Read(AgentRunMonitor monitor)
    {
        if (monitor.TryGetResult(out AgentRunResult? result))
        {
            return string.IsNullOrWhiteSpace(result.Output)
                ? (AgentConversationTurnStatus.Failed, null, NO_ANSWER_ERROR)
                : (AgentConversationTurnStatus.Completed, result.Output, null);
        }

        if (monitor.Status == AgentRunStatus.Cancelled)
        {
            return (AgentConversationTurnStatus.Cancelled, null, AgentConversationTurnErrors.CANCELLED);
        }

        string subtype = SubtypeOf(monitor);
        (AgentConversationTurnStatus status, string error) = subtype switch
        {
            AgentRunSubtypes.MODEL_REFUSAL => (AgentConversationTurnStatus.Refused, AgentConversationTurnErrors.REFUSED),
            AgentRunSubtypes.BUDGET_EXHAUSTED => (AgentConversationTurnStatus.Failed, AgentConversationTurnErrors.BUDGET_REACHED),
            AgentRunSubtypes.DEADLINE_EXCEEDED => (AgentConversationTurnStatus.Failed, AgentConversationTurnErrors.DEADLINE_REACHED),
            _ => (AgentConversationTurnStatus.Failed, string.Format(CultureInfo.InvariantCulture, GENERIC_FAILURE_ERROR, subtype)),
        };

        return (status, null, error);
    }

    /// <summary>The limit the run stopped at: the turn's spending limit or its deadline; null when it hit neither.</summary>
    private static AgentConversationTurnLimit? LimitReached(AgentRunMonitor monitor)
    {
        if (monitor.TryGetResult(out _) || monitor.Status == AgentRunStatus.Cancelled)
        {
            return null;
        }

        return SubtypeOf(monitor) switch
        {
            AgentRunSubtypes.BUDGET_EXHAUSTED => AgentConversationTurnLimit.Spending,
            AgentRunSubtypes.DEADLINE_EXCEEDED => AgentConversationTurnLimit.Time,
            _ => null,
        };
    }

    private static string SubtypeOf(AgentRunMonitor monitor)
    {
        return monitor.TryGetError(out AgentRunError? error) && error.Subtype is string reported
            ? reported
            : monitor.Status.ToString();
    }

    private static string WithTranscript(IReadOnlyList<Exchange> earlier, string prompt)
    {
        if (earlier.Count == 0)
        {
            return prompt;
        }

        var exchanges = new StringBuilder();
        foreach (Exchange exchange in earlier)
        {
            _ = exchanges.Append(_exchangeTemplate.Value
                .Replace(USER_SLOT, exchange.UserMessage, StringComparison.Ordinal)
                .Replace(ANSWER_SLOT, exchange.AnswerMarkdown ?? NO_ANSWER_TEXT, StringComparison.Ordinal));
        }

        return _transcriptTemplate.Value
            .Replace(EXCHANGES_SLOT, exchanges.ToString(), StringComparison.Ordinal)
            .Replace(MESSAGE_SLOT, prompt, StringComparison.Ordinal)
            .TrimEnd();
    }

    private static string? ActivityJsonOf(
        IReadOnlyList<AgentRunTraceFile>? traceFiles,
        AgentActivityProjectionOptions? projection)
    {
        AgentRunTraceFile? pack = traceFiles?.LastOrDefault(
            static file => file.Path == AgentRunTraceTokens.TRACE_FILE_PATH);

        return pack is null
            ? null
            : JsonSerializer.Serialize(
                AgentActivityProjector.Project(pack.Content, projection ?? AgentActivityProjectionOptions.Default),
                _activityJsonOptions);
    }

    private static string ReadResource(string name)
    {
        using var reader = new StreamReader(typeof(AgentConversationRunner).Assembly.ReadResource(name));
        return reader.ReadToEnd();
    }
}
