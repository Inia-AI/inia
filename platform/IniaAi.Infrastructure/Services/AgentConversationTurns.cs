using System.Linq.Expressions;
using ErrorOr;
using IniaAi.Application.Common.Interfaces.Services;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Services.Models.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// The shared conversation turn service. A singleton: the process-wide lock serializes the
/// numbering, the cap checks, the consumer's admission, starting a new conversation and every dispatch,
/// and each call opens its own scope for the database. A send also holds a database lock of its
/// purpose and organization (<see cref="UserDataTransactionLock"/>), so the admission holds across hosts. A dispatch claims its turn with a conditional update, so
/// a second host can never start the same turn twice. It dispatches only the purposes its host
/// serves (<see cref="AgentConversationHostPurposes"/>).
/// </summary>
public sealed class AgentConversationTurns : IAgentConversationTurns, IDisposable
{
    private const string JOB_DESCRIPTION = "Agent conversation message";
    private const string DEPLOYMENT_CAP = "deployment";
    private const string ORGANIZATION_CAP = "organization";
    private const int FIRST_MESSAGE_MAX_LENGTH = 200;
    private const string ADMISSION_LOCK_PREFIX = "agent-conversations:";

    /// <summary>
    /// How long a send waits for the organization's database lock before it is refused as busy. The
    /// wait holds this host's own lock, so every other send and dispatch of the host waits with it.
    /// </summary>
    internal TimeSpan AdmissionLockTimeout { get; set; } = TimeSpan.FromSeconds(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IJobsService _jobs;
    private readonly IAgentConversationEvents _events;
    private readonly AgentHostIdentity _host;
    private readonly AgentConversationPolicies _policies;
    private readonly ILogger<AgentConversationTurns> _logger;
    private readonly AgentConversationHostPurposes _served;
    private readonly IHostApplicationLifetime? _lifetime;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public AgentConversationTurns(
        IServiceScopeFactory scopeFactory,
        IJobsService jobs,
        IAgentConversationEvents events,
        AgentHostIdentity host,
        AgentConversationPolicies policies,
        AgentConversationHostPurposes served,
        ILogger<AgentConversationTurns> logger,
        IHostApplicationLifetime? lifetime = null)
    {
        _scopeFactory = scopeFactory;
        _jobs = jobs;
        _events = events;
        _host = host;
        _policies = policies;
        _logger = logger;
        _served = served;
        _lifetime = lifetime;
    }

    private bool Stopping => _lifetime?.ApplicationStopping.IsCancellationRequested == true;

    public async Task<ErrorOr<AgentConversationTurn>> SubmitAsync(
        AgentConversationSubmission submission,
        CancellationToken cancellationToken = default)
    {
        ErrorOr<RecordedTurn> recorded;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            using IServiceScope scope = _scopeFactory.CreateScope();
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

            // This host's lock keeps its own sends apart; the database's keeps those of every host.
            recorded = UserDataTransactionLock.IsSupported(context)
                ? await UserDataTransactionLock.RunAsync(
                    context,
                    ADMISSION_LOCK_PREFIX + submission.Purpose + ":" + submission.OrganizationId,
                    token => AdmitAndRecordAsync(scope, context, submission, token),
                    cancellationToken,
                    AdmissionLockTimeout,
                    () => AgentConversationErrors.Busy)
                : await AdmitAndRecordAsync(scope, context, submission, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AgentConversationErrors.NotFound;
        }
        catch (DbUpdateException exception)
        {
            _logger.LogWarning(
                exception,
                "Recording a turn of conversation {ConversationId} collided with another write",
                submission.ConversationId);

            return AgentConversationErrors.Busy;
        }
        finally
        {
            _ = _lock.Release();
        }

        if (recorded.IsError)
        {
            return recorded.Errors;
        }

        (AgentConversation conversation, AgentConversationTurn turn, bool busy) = recorded.Value;
        _events.Publish(AgentConversationLedger.Change(conversation, turn));
        if (!busy)
        {
            await DispatchReadyQuietlyAsync();
        }

        return await ReadTurnAsync(turn.Id) ?? turn;
    }

    /// <summary>
    /// Checks the busy refusal, the running cap and the consumer's admission, then records the turn.
    /// The caller holds the organization's lock, so what the checks counted still holds when the
    /// turn is written. A retry of the transaction runs it again from the start.
    /// </summary>
    private async Task<ErrorOr<RecordedTurn>> AdmitAndRecordAsync(
        IServiceScope scope,
        UserDataDbContext context,
        AgentConversationSubmission submission,
        CancellationToken cancellationToken)
    {
        context.ChangeTracker.Clear();
        AgentConversationPolicy policy = _policies.Of(submission.Purpose);
        AgentConversation? live = await Reachable(context, submission.OrganizationId, submission.UserId, submission.Purpose)
            .SingleOrDefaultAsync(row => row.Id == submission.ConversationId && row.EndedAt == null, cancellationToken);
        if (live is null)
        {
            return AgentConversationErrors.NotFound;
        }

        AgentConversation conversation = live;
        IQueryable<AgentConversationTurn> turns = context.Set<AgentConversationTurn>();
        bool busy = await turns.Where(InFlight).AnyAsync(row => row.ConversationId == conversation.Id, cancellationToken);

        if (policy.RefusesWhileBusy && await InFlightAbout(context, conversation).AnyAsync(cancellationToken))
        {
            return AgentConversationErrors.AlreadyRunning;
        }

        if (!busy && policy.MaxRunningTurnsPerUser is int userCap
            && await turns.CountAsync(
                row => row.UserId == submission.UserId
                    && row.DispatchedAt != null
                    && (row.Status == AgentConversationTurnStatus.Queued || row.Status == AgentConversationTurnStatus.Running)
                    && row.Conversation!.Purpose == conversation.Purpose,
                cancellationToken) >= userCap)
        {
            return AgentConversationErrors.TooManyRunning(userCap);
        }

        ErrorOr<Success> admitted = await scope.ServiceProvider.GetServices<IAgentConversationConsumer>()
            .First(consumer => consumer.Purpose == submission.Purpose)
            .AdmitAsync(submission, conversation, cancellationToken);
        if (admitted.IsError)
        {
            return admitted.Errors;
        }

        int lastNumber = await turns
            .Where(row => row.ConversationId == conversation.Id)
            .Select(static row => (int?)row.Number)
            .MaxAsync(cancellationToken) ?? 0;

        DateTime now = DateTime.UtcNow;
        conversation.ModelId = submission.ModelId;
        conversation.LastActivityAt = now;

        var turn = new AgentConversationTurn
        {
            Id = submission.TurnId ?? Guid.NewGuid().ToString(),
            ConversationId = conversation.Id,
            UserId = submission.UserId,
            Number = lastNumber + 1,
            UserMessage = submission.Message,
            ModelId = submission.ModelId,
            ContextRef = submission.ContextRef,
            CreatedAt = now,
        };
        _ = context.Set<AgentConversationTurn>().Add(turn);
        _ = await context.SaveChangesAsync(cancellationToken);

        return new RecordedTurn(conversation, turn, busy);
    }

    private sealed record RecordedTurn(AgentConversation Conversation, AgentConversationTurn Turn, bool Busy);

    public async Task<IReadOnlyList<AgentConversationSummary>> ListAsync(AgentConversationScope scope, CancellationToken cancellationToken = default)
    {
        using IServiceScope serviceScope = _scopeFactory.CreateScope();
        UserDataDbContext context = serviceScope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        return await LiveAbout(context, scope)
            .Select(static row => new AgentConversationSummary(
                row.Id,
                row.CreatedAt,
                row.Turns.Count(),
                row.Turns.OrderBy(static turn => turn.Number).Select(static turn => turn.UserMessage.Substring(0, FIRST_MESSAGE_MAX_LENGTH)).FirstOrDefault(),
                row.Turns.AsQueryable().Any(InFlight)))
            .ToListAsync(cancellationToken);
    }

    public async Task<AgentConversation?> FindAsync(AgentConversationScope scope, string conversationId, CancellationToken cancellationToken = default)
    {
        using IServiceScope serviceScope = _scopeFactory.CreateScope();
        UserDataDbContext context = serviceScope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        return await LiveAbout(context, scope).FirstOrDefaultAsync(row => row.Id == conversationId, cancellationToken);
    }

    /// <summary>Whether a turn waits or runs.</summary>
    private static readonly Expression<Func<AgentConversationTurn, bool>> InFlight =
        static turn => turn.Status == AgentConversationTurnStatus.Queued || turn.Status == AgentConversationTurnStatus.Running;

    /// <summary>The turns that wait or run in any of the user's conversations about the subject, ended ones included.</summary>
    private static IQueryable<AgentConversationTurn> InFlightAbout(UserDataDbContext context, AgentConversationScope scope)
    {
        return context.Set<AgentConversationTurn>()
            .Where(InFlight)
            .Where(row => row.Conversation!.OrganizationId == scope.OrganizationId
                && row.Conversation.UserId == scope.UserId
                && row.Conversation.Purpose == scope.Purpose
                && row.Conversation.SubjectId == scope.SubjectId);
    }

    private static IQueryable<AgentConversationTurn> InFlightAbout(UserDataDbContext context, AgentConversation conversation)
    {
        return InFlightAbout(context, new AgentConversationScope(conversation.OrganizationId, conversation.UserId, conversation.Purpose, conversation.SubjectId ?? string.Empty));
    }

    /// <summary>The user's live conversations about the subject, newest first.</summary>
    private static IQueryable<AgentConversation> LiveAbout(UserDataDbContext context, AgentConversationScope scope)
    {
        return Reachable(context, scope.OrganizationId, scope.UserId, scope.Purpose)
            .AsNoTracking()
            .Where(row => row.SubjectId == scope.SubjectId && row.EndedAt == null)
            .OrderByDescending(static row => row.CreatedAt)
            .ThenByDescending(static row => row.Id);
    }

    public async Task<ErrorOr<AgentConversation>> StartNewAsync(AgentConversationScope scope, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            using IServiceScope serviceScope = _scopeFactory.CreateScope();
            UserDataDbContext context = serviceScope.ServiceProvider.GetRequiredService<UserDataDbContext>();

            if (await InFlightAbout(context, scope).AnyAsync(cancellationToken))
            {
                return AgentConversationErrors.StillAnswering;
            }

            AgentConversation? newest = await LiveAbout(context, scope).FirstOrDefaultAsync(cancellationToken);
            if (newest is not null && !await context.Set<AgentConversationTurn>().AnyAsync(row => row.ConversationId == newest.Id, cancellationToken))
            {
                return newest;
            }

            var opened = new AgentConversation
            {
                OrganizationId = scope.OrganizationId,
                UserId = scope.UserId,
                Purpose = scope.Purpose,
                SubjectId = scope.SubjectId,
            };
            _ = context.Set<AgentConversation>().Add(opened);
            _ = await context.SaveChangesAsync(cancellationToken);
            return opened;
        }
        finally
        {
            _ = _lock.Release();
        }
    }

    public async Task<ErrorOr<Success>> CancelAsync(AgentConversationTurnKey key, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

        IQueryable<string> reachable = Reachable(context, key.OrganizationId, key.UserId, key.Purpose).Select(static row => row.Id);
        AgentConversationTurn? turn = await context.Set<AgentConversationTurn>()
            .AsNoTracking()
            .Include(static row => row.Conversation)
            .SingleOrDefaultAsync(
                row => row.Id == key.TurnId && reachable.Contains(row.ConversationId),
                cancellationToken);

        if (turn is null)
        {
            return AgentConversationErrors.NotFound;
        }

        if (!turn.Status.IsInFlight())
        {
            return Result.Success;
        }

        AgentConversationLedger ledger = scope.ServiceProvider.GetRequiredService<AgentConversationLedger>();

        if (turn.DispatchedAt is null)
        {
            AgentConversationTurn? dispatched = await CancelWaitingAsync(ledger, turn.Id, AgentConversationTurnErrors.CANCELLED, cancellationToken);
            if (dispatched is null)
            {
                await DispatchReadyQuietlyAsync();
                return Result.Success;
            }

            if (!dispatched.Status.IsInFlight())
            {
                return Result.Success;
            }

            turn = dispatched;
        }

        // Before the run is told to stop: from here the platform's tools refuse the turn's calls,
        // though its run takes a while to end.
        _ = await context.Set<AgentConversationTurn>()
            .Where(row => row.Id == turn.Id && row.StopRequestedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.StopRequestedAt, DateTime.UtcNow), cancellationToken);

        // The job is this host's for as long as the job service still lists it; cancelling marks
        // it finished at once, so "not finished" would stop recognising it on a second click.
        if (turn.JobId is not null && _jobs.GetJob(turn.JobId) is not null)
        {
            _jobs.CancelJob(turn.JobId);
            return Result.Success;
        }

        if (turn.HostInstanceId == _host.InstanceId)
        {
            _ = await ledger.AbandonAsync(turn.Id, AgentConversationTurnStatus.Cancelled, AgentConversationTurnErrors.CANCELLED);
            await DispatchReadyQuietlyAsync();
            return Result.Success;
        }

        // Read again now that the stop is written: a run recorded since is this call's to cancel, and
        // the host that runs the turn cancels one it records later.
        turn = await context.Set<AgentConversationTurn>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == turn.Id, cancellationToken);
        if (turn is null || !turn.Status.IsInFlight() || turn.RunExecutionId is null)
        {
            return Result.Success;
        }

        IAgentRunExecutor? executor = scope.ServiceProvider.GetService<IAgentRunExecutor>();
        if (executor is null)
        {
            return AgentConversationErrors.StartingElsewhere;
        }

        // The host that runs the turn sees its run end Cancelled and settles and bills it.
        await executor.CancelQuietlyAsync(turn.RunExecutionId);
        return Result.Success;
    }

    public async Task EndAsync(
        string organizationId,
        string userId,
        string purpose,
        string conversationId,
        CancellationToken cancellationToken = default)
    {
        List<AgentConversationTurnChanged> changes;
        await _lock.WaitAsync(cancellationToken);
        try
        {
            using IServiceScope scope = _scopeFactory.CreateScope();
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

            DateTime now = DateTime.UtcNow;
            int ended = await Reachable(context, organizationId, userId, purpose)
                .Where(row => row.Id == conversationId && row.EndedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.EndedAt, now), cancellationToken);
            if (ended == 0)
            {
                return;
            }

            changes = await AgentConversationEnding.CancelWaitingTurnsAsync(
                context, context.Set<AgentConversation>().Where(row => row.Id == conversationId).Select(static row => row.Id), cancellationToken);
        }
        finally
        {
            _ = _lock.Release();
        }

        foreach (AgentConversationTurnChanged change in changes)
        {
            _events.Publish(change);
        }
    }

    /// <summary>
    /// Starts waiting turns oldest first, one conversation at a time, each only when its
    /// conversation has no dispatched turn in flight and its user, organization and purpose are
    /// under their caps. The pass holds the lock and reads the running counts once, keeping them
    /// current as it starts turns, so a turn over its organization's or the purpose's cap is passed
    /// over without a query, and a turn held by its organization's cap does not hold back another
    /// organization's. Skipped while the host is stopping, so a turn settled by shutdown does not
    /// start its successor; the next startup does.
    /// </summary>
    public async Task<int> DispatchReadyAsync(CancellationToken cancellationToken = default)
    {
        if (Stopping)
        {
            return 0;
        }

        await _lock.WaitAsync(cancellationToken);
        try
        {
            using IServiceScope scope = _scopeFactory.CreateScope();
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            var waiting = await context.Set<AgentConversationTurn>()
                .AsNoTracking()
                .ServedBy(_served)
                .Where(static row => row.Status == AgentConversationTurnStatus.Queued && row.DispatchedAt == null)
                .Select(static row => new { row.ConversationId, row.CreatedAt, row.Conversation!.Purpose, row.Conversation.OrganizationId })
                .ToListAsync(cancellationToken);

            RunningTurns running = await RunningTurns.ReadAsync(context, _served, cancellationToken);
            var logged = new HashSet<(string Purpose, string HeldBy)>();
            int started = 0;
            foreach (var conversation in waiting
                .GroupBy(static row => (row.ConversationId, row.Purpose, row.OrganizationId))
                .OrderBy(static group => group.Min(static row => row.CreatedAt)))
            {
                if (Stopping)
                {
                    break;
                }

                (string conversationId, string purpose, string organizationId) = conversation.Key;
                AgentConversationPolicy policy = _policies.Of(purpose);
                if (policy.MaxRunningTurnsPerDeployment is int deploymentCap && running.Of(purpose) >= deploymentCap)
                {
                    LogAdmissionWaitOnce(logged, purpose, DEPLOYMENT_CAP, deploymentCap);
                    continue;
                }

                if (policy.MaxRunningTurnsPerOrganization is int organizationCap && running.OfOrganization(purpose, organizationId) >= organizationCap)
                {
                    LogAdmissionWaitOnce(logged, purpose, ORGANIZATION_CAP, organizationCap);
                    continue;
                }

                if (await DispatchNextLockedAsync(scope, conversationId, running, cancellationToken))
                {
                    started++;
                }
            }

            return started;
        }
        finally
        {
            _ = _lock.Release();
        }
    }

    /// <summary>
    /// <see cref="DispatchReadyAsync"/> for a caller whose own work is already done: a send, a
    /// cancel or a settled turn. A fault is logged, never thrown; the turn sweep starts the turns.
    /// </summary>
    public async Task DispatchReadyQuietlyAsync()
    {
        try
        {
            _ = await DispatchReadyAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Starting the next waiting turns failed; the turn sweep starts them");
        }
    }

    public void Dispose()
    {
        _lock.Dispose();
    }

    /// <summary>
    /// Starts the conversation's lowest waiting turn when nothing of the conversation is running and
    /// its user is under the purpose's cap. The caller read it from the purposes this host serves
    /// and checked the purpose's and the organization's caps.
    /// </summary>
    private async Task<bool> DispatchNextLockedAsync(
        IServiceScope scope,
        string conversationId,
        RunningTurns running,
        CancellationToken cancellationToken)
    {
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        IQueryable<AgentConversationTurn> turns = context.Set<AgentConversationTurn>().AsNoTracking();

        if (await turns.AnyAsync(
            row => row.ConversationId == conversationId
                && row.DispatchedAt != null
                && (row.Status == AgentConversationTurnStatus.Queued || row.Status == AgentConversationTurnStatus.Running),
            cancellationToken))
        {
            return false;
        }

        AgentConversationTurn? next = await turns
            .Include(static row => row.Conversation)
            .Where(row => row.ConversationId == conversationId
                && row.Status == AgentConversationTurnStatus.Queued
                && row.DispatchedAt == null)
            .OrderBy(static row => row.Number)
            .FirstOrDefaultAsync(cancellationToken);
        if (next is null)
        {
            return false;
        }

        AgentConversation conversation = next.Conversation!;
        if (_policies.Of(conversation.Purpose).MaxRunningTurnsPerUser is int userCap
            && running.OfUser(conversation.Purpose, next.UserId) >= userCap)
        {
            return false;
        }

        string turnId = next.Id;
        // A purpose that refuses while busy runs one turn per holder and subject at a time, so the
        // claim also loses to a turn of another of that holder's conversations a second host started.
        IQueryable<AgentConversationTurn> rivals = _policies.Of(conversation.Purpose).RefusesWhileBusy
            ? InFlightAbout(context, conversation)
            : context.Set<AgentConversationTurn>().Where(other => other.ConversationId == conversationId).Where(InFlight);
        var job = new DelegatedJob(
            conversation.OrganizationId,
            next.UserId,
            JOB_DESCRIPTION,
            (provider, token) => provider.GetRequiredService<AgentConversationTurnJob>().RunAsync(turnId, token));

        DateTime now = DateTime.UtcNow;
        int claimed = await context.Set<AgentConversationTurn>()
            .Where(row => row.Id == turnId
                && row.Status == AgentConversationTurnStatus.Queued
                && row.DispatchedAt == null
                && !rivals.Any(other => other.DispatchedAt != null))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(row => row.DispatchedAt, now)
                    .SetProperty(row => row.JobId, job.Id)
                    .SetProperty(row => row.HostInstanceId, _host.InstanceId),
                cancellationToken);
        if (claimed == 0)
        {
            return false;
        }

        try
        {
            _jobs.Execute(job, shouldUseQueue: false);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Starting conversation turn {TurnId} failed", turnId);
            _ = await scope.ServiceProvider.GetRequiredService<AgentConversationLedger>().SettleAsync(
                turnId,
                new AgentConversationVerdict(AgentConversationTurnStatus.Failed, null, 0m, AgentConversationTurnErrors.START_FAILED));

            return false;
        }

        running.Add(conversation.Purpose, conversation.OrganizationId, next.UserId);
        return true;
    }

    /// <summary>Logs the first waiting turn a cap holds in a pass, once per purpose and cap.</summary>
    private void LogAdmissionWaitOnce(HashSet<(string Purpose, string HeldBy)> logged, string purpose, string heldBy, int cap)
    {
        if (logged.Add((purpose, heldBy)))
        {
            _logger.LogInformation(
                AgentConversationLogEvents.ADMISSION_WAIT + ": purpose {Purpose} has turns waiting on the {HeldBy} cap of {Cap}",
                purpose,
                heldBy,
                cap);
        }
    }

    /// <summary>
    /// The purpose's conversations of the organization that <paramref name="userId"/> may read,
    /// send to, cancel in and end: those the user holds.
    /// </summary>
    private static IQueryable<AgentConversation> Reachable(UserDataDbContext context, string organizationId, string userId, string purpose)
    {
        return context.Set<AgentConversation>()
            .Where(row => row.OrganizationId == organizationId && row.Purpose == purpose && row.UserId == userId);
    }

    /// <summary>
    /// Cancels a waiting turn under the lock, so a dispatch cannot claim it between the check and
    /// the write. Null when it cancelled the turn or the turn is gone; the turn as it now stands when
    /// a dispatch pass started it first, for the caller to stop it as a dispatched turn.
    /// </summary>
    private async Task<AgentConversationTurn?> CancelWaitingAsync(
        AgentConversationLedger ledger,
        string turnId,
        string error,
        CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            AgentConversationTurn? turn = await ReadTurnAsync(turnId);
            if (turn is null || !turn.IsWaiting())
            {
                return turn;
            }

            _ = await ledger.SettleAsync(
                turnId, new AgentConversationVerdict(AgentConversationTurnStatus.Cancelled, null, 0m, error));
            return null;
        }
        finally
        {
            _ = _lock.Release();
        }
    }

    private async Task<AgentConversationTurn?> ReadTurnAsync(string turnId)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

        return await context.Set<AgentConversationTurn>()
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == turnId, CancellationToken.None);
    }
}

/// <summary>
/// The dispatched turns in flight of the purposes a host serves, counted once by purpose,
/// organization and user, and kept current as the pass that read them starts more.
/// </summary>
internal sealed class RunningTurns
{
    private readonly Dictionary<string, int> _byPurpose = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Purpose, string OrganizationId), int> _byOrganization = [];
    private readonly Dictionary<(string Purpose, string UserId), int> _byUser = [];

    public static async Task<RunningTurns> ReadAsync(
        UserDataDbContext context,
        AgentConversationHostPurposes served,
        CancellationToken cancellationToken)
    {
        var groups = await context.Set<AgentConversationTurn>()
            .AsNoTracking()
            .ServedBy(served)
            .Where(static row => row.DispatchedAt != null
                && (row.Status == AgentConversationTurnStatus.Queued || row.Status == AgentConversationTurnStatus.Running))
            .GroupBy(static row => new { row.Conversation!.Purpose, row.Conversation.OrganizationId, row.UserId })
            .Select(static group => new { group.Key.Purpose, group.Key.OrganizationId, group.Key.UserId, Count = group.Count() })
            .ToListAsync(cancellationToken);

        var running = new RunningTurns();
        foreach (var group in groups)
        {
            running.Add(group.Purpose, group.OrganizationId, group.UserId, group.Count);
        }

        return running;
    }

    public int Of(string purpose)
    {
        return _byPurpose.GetValueOrDefault(purpose);
    }

    public int OfOrganization(string purpose, string organizationId)
    {
        return _byOrganization.GetValueOrDefault((purpose, organizationId));
    }

    public int OfUser(string purpose, string userId)
    {
        return _byUser.GetValueOrDefault((purpose, userId));
    }

    public void Add(string purpose, string organizationId, string userId, int count = 1)
    {
        _byPurpose[purpose] = Of(purpose) + count;
        _byOrganization[(purpose, organizationId)] = OfOrganization(purpose, organizationId) + count;
        _byUser[(purpose, userId)] = OfUser(purpose, userId) + count;
    }
}

internal static class AgentConversationHostFilter
{
    /// <summary>The turns of the purposes <paramref name="served"/> names.</summary>
    public static IQueryable<AgentConversationTurn> ServedBy(
        this IQueryable<AgentConversationTurn> turns,
        AgentConversationHostPurposes served)
    {
        IReadOnlyList<string> purposes = served.Purposes;
        return turns.Where(row => purposes.Contains(row.Conversation!.Purpose));
    }
}
