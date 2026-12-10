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
/// numbering, the cap checks, the consumer's admission, opening a shared conversation and every
/// dispatch, and each call
/// opens its own scope for the database. A dispatch claims its turn with a conditional update, so
/// a second host can never start the same turn twice. It dispatches only the purposes its host
/// serves (<see cref="AgentConversationHostPurposes"/>).
/// </summary>
public sealed class AgentConversationTurns : IAgentConversationTurns, IDisposable
{
    private const string JOB_DESCRIPTION = "Agent conversation message";
    private const string DEPLOYMENT_CAP = "deployment";
    private const string ORGANIZATION_CAP = "organization";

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
        AgentConversationTurn turn;
        AgentConversation conversation;
        bool busy;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            using IServiceScope scope = _scopeFactory.CreateScope();
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
            AgentConversationPolicy policy = _policies.Of(submission.Purpose);

            AgentConversation? live = await Reachable(context, submission.OrganizationId, submission.UserId, submission.Purpose)
                .SingleOrDefaultAsync(row => row.Id == submission.ConversationId && row.EndedAt == null, cancellationToken);
            if (live is null)
            {
                return AgentConversationErrors.NotFound;
            }

            conversation = live;
            IQueryable<AgentConversationTurn> turns = context.Set<AgentConversationTurn>();
            busy = await turns.AnyAsync(
                row => row.ConversationId == conversation.Id
                    && (row.Status == AgentConversationTurnStatus.Queued || row.Status == AgentConversationTurnStatus.Running),
                cancellationToken);

            if (busy && policy.RefusesWhileBusy)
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

            turn = new AgentConversationTurn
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

            try
            {
                _ = await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return AgentConversationErrors.NotFound;
            }
            catch (DbUpdateException exception)
            {
                _logger.LogWarning(
                    exception,
                    "Recording turn {Number} of conversation {ConversationId} collided with another write",
                    turn.Number,
                    conversation.Id);

                return AgentConversationErrors.Busy;
            }
        }
        finally
        {
            _ = _lock.Release();
        }

        _events.Publish(AgentConversationLedger.Change(conversation, turn));
        if (!busy)
        {
            await DispatchReadyQuietlyAsync();
        }

        return await ReadTurnAsync(turn.Id) ?? turn;
    }

    public async Task<AgentConversation?> FindSharedAsync(
        string organizationId,
        string userId,
        string purpose,
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        return await LiveShared(context, organizationId, userId, purpose, subjectId).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// The subject's live conversations the user may reach, oldest first, so a second host that
    /// opened one at the same moment still leaves every reader on the same conversation.
    /// </summary>
    private IQueryable<AgentConversation> LiveShared(UserDataDbContext context, string organizationId, string userId, string purpose, string subjectId)
    {
        return Reachable(context, organizationId, userId, purpose)
            .AsNoTracking()
            .Where(row => row.SubjectId == subjectId && row.EndedAt == null)
            .OrderBy(static row => row.CreatedAt);
    }

    public async Task<AgentConversation> OpenSharedAsync(
        string organizationId,
        string purpose,
        string subjectId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (!_policies.Of(purpose).SharedBySubject)
        {
            throw new InvalidOperationException($"Agent conversations of purpose '{purpose}' are not shared by subject");
        }

        await _lock.WaitAsync(cancellationToken);
        try
        {
            using IServiceScope scope = _scopeFactory.CreateScope();
            UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();

            AgentConversation? live = await LiveShared(context, organizationId, userId, purpose, subjectId).FirstOrDefaultAsync(cancellationToken);
            if (live is not null)
            {
                return live;
            }

            var opened = new AgentConversation
            {
                OrganizationId = organizationId,
                UserId = userId,
                Purpose = purpose,
                SubjectId = subjectId,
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
                row => row.Id == key.TurnId && reachable.Contains(row.ConversationId) && (key.IsAdmin || row.UserId == key.UserId),
                cancellationToken);

        if (turn is null)
        {
            return AgentConversationErrors.NotFound;
        }

        if (!turn.Status.IsInFlight())
        {
            return Result.Success;
        }

        // Written before the stop, outside the status token, so whichever party settles the turn
        // Cancelled finds who asked for it; put back when this stop is refused.
        string? stoppedBefore = turn.StoppedByUserId;
        await RecordStopperAsync(context, turn.Id, key.UserId, cancellationToken);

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

        IAgentRunExecutor? executor = scope.ServiceProvider.GetService<IAgentRunExecutor>();
        if (turn.RunExecutionId is null || executor is null)
        {
            await RecordStopperAsync(context, turn.Id, stoppedBefore, cancellationToken);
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
                && !context.Set<AgentConversationTurn>().Any(other => other.ConversationId == row.ConversationId
                    && other.DispatchedAt != null
                    && (other.Status == AgentConversationTurnStatus.Queued || other.Status == AgentConversationTurnStatus.Running)))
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
    /// The purpose's conversations of the organization that <paramref name="userId"/> may send to,
    /// cancel in and end: every one when the purpose shares conversations by subject, otherwise
    /// only those the user holds.
    /// </summary>
    private IQueryable<AgentConversation> Reachable(UserDataDbContext context, string organizationId, string userId, string purpose)
    {
        bool shared = _policies.Of(purpose).SharedBySubject;
        return context.Set<AgentConversation>()
            .Where(row => row.OrganizationId == organizationId && row.Purpose == purpose && (shared || row.UserId == userId));
    }

    private static Task RecordStopperAsync(UserDataDbContext context, string turnId, string? userId, CancellationToken cancellationToken)
    {
        return context.Set<AgentConversationTurn>()
            .Where(row => row.Id == turnId
                && (row.Status == AgentConversationTurnStatus.Queued || row.Status == AgentConversationTurnStatus.Running))
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.StoppedByUserId, userId), cancellationToken);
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
