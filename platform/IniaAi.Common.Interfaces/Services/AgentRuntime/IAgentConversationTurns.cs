using ErrorOr;
using IniaAi.Domain.Entities.AgentRuntime;

namespace IniaAi.Common.Interfaces.Services.AgentRuntime;

/// <summary>
/// The shared layer's conversation turns: numbering, the per-user, per-organization and per-deployment running caps,
/// the order within a conversation, starting waiting turns, cancel, and ending a conversation. A consumer
/// registers an <see cref="IAgentConversationConsumer"/> for its purpose and supplies what a turn
/// reads; everything a turn needs to start, run and settle lives here.
/// <para>
/// Single process by design: turns run as jobs in the host's memory, and the cap and the
/// numbering are checked under a process-wide lock against the database. A second host racing
/// the same conversation is caught by the unique turn number and answered with
/// <see cref="AgentConversationErrors.Busy"/>. Each host counts the caps under its own lock, so
/// dispatch passes that overlap on two hosts can each start turns up to the cap.
/// </para>
/// </summary>
public interface IAgentConversationTurns
{
    /// <summary>
    /// Records a message as the conversation's next turn and returns it. When the conversation is
    /// idle the turn starts at once; when an earlier turn is still in flight it waits, and starts
    /// on its own when the turns before it have settled, in order. A waiting turn survives a
    /// restart. Refused with <see cref="AgentConversationErrors.TooManyRunning"/> only when the
    /// turn would start now and the user already has the purpose's cap of turns running, and with
    /// <see cref="AgentConversationErrors.AlreadyRunning"/> when the purpose refuses a message
    /// while one of the user's about the same subject is in flight, in this conversation or
    /// another (<see cref="AgentConversationPolicy.RefusesWhileBusy"/>). A turn
    /// over the purpose's deployment cap is recorded and waits; it is never refused for it. The
    /// purpose's consumer admits each message last (<see cref="IAgentConversationConsumer.AdmitAsync"/>),
    /// and its refusal is returned as it is.
    /// <para>
    /// The sender is <see cref="AgentConversationSubmission.UserId"/>; a conversation takes a
    /// message only from the user who holds it.
    /// </para>
    /// </summary>
    Task<ErrorOr<AgentConversationTurn>> SubmitAsync(
        AgentConversationSubmission submission,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The user's live conversations about the subject, newest first, each with how many messages
    /// it holds, its first message and whether one of them waits or runs.
    /// </summary>
    Task<IReadOnlyList<AgentConversationSummary>> ListAsync(AgentConversationScope scope, CancellationToken cancellationToken = default);

    /// <summary>One of the user's live conversations about the subject; null for any other.</summary>
    Task<AgentConversation?> FindAsync(AgentConversationScope scope, string conversationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a new, empty conversation about the subject for the user and returns it, or returns
    /// their newest one when it has no message yet. Every earlier conversation stays live, so the
    /// user can go back to it and continue it; its retention is its purpose's. Refused with
    /// <see cref="AgentConversationErrors.StillAnswering"/> while a message of any of the user's
    /// conversations about the subject waits or runs.
    /// </summary>
    Task<ErrorOr<AgentConversation>> StartNewAsync(AgentConversationScope scope, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops a turn of a conversation the user holds. A waiting turn is marked Cancelled. A turn this host runs is cancelled
    /// through its job, which bills the spend and settles the row. A turn another host runs is
    /// cancelled on the runtime by its run id, and that host settles it. While that turn's first or next run
    /// is still starting, the stop is recorded, and that host cancels the run once it has recorded it.
    /// Refused with <see cref="AgentConversationErrors.StartingElsewhere"/> only when this host has no
    /// agent runtime to cancel another host's run with. A turn whose
    /// host is this one but whose job is gone is settled here, its run cancelled and billed.
    /// </summary>
    Task<ErrorOr<Success>> CancelAsync(AgentConversationTurnKey key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends a conversation the user may reach, as <see cref="CancelAsync"/> reaches one: it takes no more messages, its waiting turns are cancelled, a turn
    /// already running finishes, and the next retention sweep deletes it.
    /// </summary>
    Task EndAsync(
        string organizationId,
        string userId,
        string purpose,
        string conversationId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts every waiting turn of a purpose this host serves whose predecessors have settled,
    /// oldest first, within each user's, organization's and purpose's caps. Runs on a send, a
    /// cancel and a settled turn (without throwing there), and on a host's startup and periodic
    /// sweep, where a fault throws. Returns how many turns started.
    /// </summary>
    Task<int> DispatchReadyAsync(CancellationToken cancellationToken = default);
}

/// <param name="ContextRef">The consumer's reference for what the turn reads, stored on the turn.</param>
public sealed record AgentConversationSubmission(
    string OrganizationId,
    string UserId,
    string Purpose,
    string ConversationId,
    string Message,
    string ModelId,
    string? ContextRef)
{
    /// <summary>
    /// The new turn's id, for a consumer that records its own rows about the turn before
    /// submitting it, so a turn that starts at once finds them. Null takes a fresh id.
    /// </summary>
    public string? TurnId { get; init; }
}

/// <summary>One user's conversations of a purpose about one subject.</summary>
public sealed record AgentConversationScope(string OrganizationId, string UserId, string Purpose, string SubjectId);

/// <param name="FirstMessage">The first 200 characters of the first message; null while the conversation has no message.</param>
/// <param name="Answering">Whether a message of the conversation waits or runs.</param>
public sealed record AgentConversationSummary(string Id, DateTime CreatedAt, int MessageCount, string? FirstMessage, bool Answering);

/// <param name="UserId">The user acting on the turn.</param>
public sealed record AgentConversationTurnKey(string OrganizationId, string UserId, string Purpose, string TurnId);

/// <summary>
/// What a consumer of agent conversations supplies to the shared layer, registered once per
/// purpose. Resolved inside a scope, so it may depend on scoped services.
/// </summary>
public interface IAgentConversationConsumer
{
    /// <summary>The <see cref="AgentConversation.Purpose"/> this consumer owns.</summary>
    string Purpose { get; }

    AgentConversationPolicy Policy { get; }

    /// <summary>How the purpose's spend is recorded, also for a turn settled by recovery.</summary>
    AgentConversationBilling Billing(AgentConversation conversation);

    /// <summary>
    /// Admits a message before its turn is recorded, or refuses it with the reason its sender
    /// reads. Called under the shared layer's lock of the purpose and organization, which holds on
    /// every host and in a transaction of the scope's own UserData context, after the busy refusal
    /// and the running caps, so messages sent at the same moment are admitted one at a time and each
    /// turn admitted is recorded, waiting or running, before the next message is admitted. It may
    /// run again when a transient database fault retries the transaction. Admits every message
    /// unless the consumer says otherwise.
    /// </summary>
    Task<ErrorOr<Success>> AdmitAsync(AgentConversationSubmission submission, AgentConversation conversation, CancellationToken cancellationToken)
    {
        return Task.FromResult<ErrorOr<Success>>(Result.Success);
    }

    /// <summary>Builds what the turn's run reads. A fault here settles the turn Failed.</summary>
    Task<AgentConversationTurnRequest> StageTurnAsync(
        AgentConversationTurn turn,
        AgentConversation conversation,
        CancellationToken cancellationToken);

    /// <summary>
    /// Undoes what a turn left half done, once it settled without an answer: stopped, failed or
    /// declined. A turn that keeps an earlier round's answer completed, so it is not undone. Called
    /// at most once per turn, before anyone is told the turn changed. A fault here is logged and
    /// changes nothing about how the turn settled.
    /// </summary>
    Task TurnUnfinishedAsync(string turnId, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <summary>
    /// Drops what the consumer keeps of turns settled before the retention window that may hold
    /// what the agent read, for turns of a conversation still in use. Called once per turn; a sweep
    /// that fails before it marks the turn pruned calls it again, so it must be safe to repeat.
    /// </summary>
    Task PruneTurnsAsync(IReadOnlyList<string> turnIds, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <summary>
    /// Drops what the consumer keeps outside the conversation's own rows, just before the ended
    /// conversation is deleted with everything that hangs off it. A fault here is logged and does not
    /// hold the conversation back; what is left behind is for <see cref="SweepLeftoversAsync"/>. A
    /// sweep that fails to delete the conversation calls it again, so it must be safe to repeat.
    /// </summary>
    Task ConversationDeletingAsync(AgentConversation conversation, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <summary>
    /// Drops what the consumer kept for conversations that are gone, such as those deleted with their
    /// subject. Called once per retention sweep; a fault here is logged.
    /// </summary>
    Task SweepLeftoversAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}

/// <param name="RetentionDays">How long a conversation may sit idle before it ends, and how long a
/// settled turn keeps what its agent read.</param>
/// <param name="MaxRunningTurnsPerUser">How many dispatched turns one user may have in flight
/// across the purpose's conversations. Waiting turns do not count. Null sets no per-user cap.</param>
/// <param name="TurnDeadline">How long one turn may take, admission included. The overdue sweep
/// fails a turn still in flight this long after dispatch, plus the deployment's margin.</param>
public sealed record AgentConversationPolicy(int RetentionDays, int? MaxRunningTurnsPerUser, TimeSpan TurnDeadline)
{
    /// <summary>
    /// Whether retention ends a conversation idle past <see cref="RetentionDays"/>. False keeps it
    /// until its consumer deletes its subject; its old turns still lose what the agent read.
    /// </summary>
    public bool EndsWhenIdle { get; init; } = true;

    /// <summary>
    /// Whether a message sent while a turn of any of the user's conversations about the same
    /// subject is waiting or running is refused with <see cref="AgentConversationErrors.AlreadyRunning"/>
    /// instead of waiting its turn, so one user's messages about a subject never run side by side.
    /// </summary>
    public bool RefusesWhileBusy { get; init; }

    /// <summary>
    /// How many dispatched turns of the purpose may be in flight on the deployment, counted in the
    /// database. A turn over it waits, and the purpose's waiting turns start oldest first: none
    /// starts while an older one of another conversation that its organization's cap lets start
    /// still waits. An older turn held by its organization's cap does not hold back another
    /// organization's. Null sets no cap. Dispatch passes that overlap on two hosts serving the
    /// purpose can each start turns up to the cap.
    /// </summary>
    public int? MaxRunningTurnsPerDeployment { get; init; }

    /// <summary>
    /// How many dispatched turns of the purpose one organization may have in flight, inside
    /// <see cref="MaxRunningTurnsPerDeployment"/>, so one busy organization cannot hold every slot.
    /// A turn over it waits, and the organization's waiting turns start oldest first; it does not
    /// hold back another organization's turn. Null sets no cap.
    /// </summary>
    public int? MaxRunningTurnsPerOrganization { get; init; }
}

/// <summary>
/// The purposes whose turns a host runs: it dispatches, recovers at startup and sweeps for overdue
/// turns only those. A host that declares none runs no turns. Retention covers every purpose
/// wherever it runs.
/// </summary>
public sealed class AgentConversationHostPurposes
{
    public AgentConversationHostPurposes(IEnumerable<string> purposes)
    {
        Purposes = [.. purposes.Distinct(StringComparer.Ordinal)];
    }

    public IReadOnlyList<string> Purposes { get; }
}

/// <summary>
/// The in-process feed of turn status changes, for a consumer's live surface. Raised on a
/// background thread; a handler must be quick and must not throw.
/// </summary>
public interface IAgentConversationEvents
{
    event EventHandler<AgentConversationTurnChanged>? TurnChanged;

    void Publish(AgentConversationTurnChanged change);
}

public sealed record AgentConversationTurnChanged(
    string OrganizationId,
    string Purpose,
    string ConversationId,
    string TurnId,
    int TurnNumber,
    AgentConversationTurnStatus Status);

public static class AgentConversationErrors
{
    public const string NOT_FOUND_CODE = "AgentConversation.NotFound";
    public const string TOO_MANY_RUNNING_CODE = "AgentConversation.TooManyRunning";
    public const string BUSY_CODE = "AgentConversation.Busy";
    public const string STARTING_ELSEWHERE_CODE = "AgentConversation.StartingElsewhere";
    public const string ALREADY_RUNNING_CODE = "AgentConversation.AlreadyRunning";
    public const string STILL_ANSWERING_CODE = "AgentConversation.StillAnswering";

    public static Error NotFound => Error.NotFound(
        NOT_FOUND_CODE, "That conversation does not exist, has ended, or is not yours.");

    public static Error TooManyRunning(int cap) => Error.Conflict(
        TOO_MANY_RUNNING_CODE, $"You already have {cap} messages running. Wait for one to finish.");

    public static Error Busy => Error.Conflict(
        BUSY_CODE, "Another message was being recorded at the same moment. Send it again.");

    public static Error StartingElsewhere => Error.Conflict(
        STARTING_ELSEWHERE_CODE, "The message runs on another server and could not be stopped from here. Try again in a moment.");

    public static Error AlreadyRunning => Error.Conflict(
        ALREADY_RUNNING_CODE, "Inia is still answering your message in this or another of your conversations on this report. Wait for its answer or stop it, then send this one.");

    public static Error StillAnswering => Error.Conflict(
        STILL_ANSWERING_CODE, "Your last message has not been answered yet. Wait for its answer or stop it, then start a new conversation.");
}

/// <summary>The plain-language reasons a turn shows when it did not complete.</summary>
public static class AgentConversationTurnErrors
{
    public const string CANCELLED = "The message was stopped.";
    public const string ABANDONED = "The application restarted while this message was running.";
    public const string OVERDUE = "The message took too long and was stopped.";
    public const string RUNTIME_OFF = "The agent runtime is not available on this deployment.";
    public const string STAGING_FAILED = "The message could not be prepared for the agent.";
    public const string START_FAILED = "The message could not be started.";
    public const string INTERNAL_FAILURE = "Something went wrong while the agent answered this message.";
    public const string CONVERSATION_ENDED = "The conversation ended before this message started.";
    public const string BUDGET_REACHED = "The message reached its spending limit before the agent finished.";
    public const string DEADLINE_REACHED = "The message ran out of time before the agent finished.";
    public const string REFUSED = "The agent declined this message. Reword it and send it again.";
}
