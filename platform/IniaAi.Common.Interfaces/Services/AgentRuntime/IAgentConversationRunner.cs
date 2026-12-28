using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.TokenUsage.Enums;
using TokenExecutionContext = IniaAi.Domain.Entities.TokenUsage.Enums.ExecutionContext;

namespace IniaAi.Common.Interfaces.Services.AgentRuntime;

/// <summary>
/// Runs one turn of an <see cref="AgentConversation"/> on the agent runtime: the shared layer's
/// conversation capability, usable by any consumer that holds a conversation with an agent. It
/// owns the turn's run identity, the continuation from the previous turn's session bundle (with
/// a fresh start that replays the transcript when there is nothing to resume), bundle custody,
/// the live activity feed, the spend record and the turn row's status. The consumer supplies
/// what the run reads: prompt, documents, skills and model.
/// </summary>
public interface IAgentConversationRunner
{
    /// <summary>
    /// Runs the turn to its end and returns how it settled. The turn row must exist with status
    /// Queued. Never throws: a run that failed, and any fault of the runner's own (loading the
    /// turn, reading the session bundle, writing the row), settles the turn Failed with the
    /// spend so far recorded, or Completed when the turn holds the answer of a finished round. The one
    /// exception is a cancelled token, which cancels the run, records the spend so far, settles the
    /// turn Cancelled, or Completed with such an answer, and then propagates the cancellation unless
    /// a finished round's answer completed the turn.
    /// The row is written only while it is still in flight, so a turn another party settled
    /// first keeps its verdict and only gains spend it was missing.
    /// </summary>
    Task<AgentConversationTurnOutcome> RunTurnAsync(
        AgentConversationTurnRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// What one turn's run reads. Its spend is billed as the purpose's consumer declares
/// (<see cref="IAgentConversationConsumer.Billing"/>).
/// </summary>
/// <param name="TurnId">The Queued turn row this run answers.</param>
/// <param name="Prompt">The turn's message as the agent reads it.</param>
public sealed record AgentConversationTurnRequest(string TurnId, string Prompt)
{
    public string? SystemPrompt { get; init; }

    public IReadOnlyList<AgentRunDocument> Documents { get; init; } = [];

    public IReadOnlyList<AgentRunSkillFile> SkillFiles { get; init; } = [];

    /// <summary>
    /// What the turn may spend and take, and its effort. The runner holds budget, deadline and
    /// turns under the runtime's published ceilings. Null sets no limit and the conversation's effort.
    /// </summary>
    public AgentMessageLimits? Limits { get; init; }

    /// <summary>
    /// Whether the turn may continue the previous turn's session. False starts every turn fresh
    /// with the transcript in its prompt and keeps no session bundle.
    /// </summary>
    public bool ResumeSession { get; init; } = true;

    /// <summary>
    /// Whether the turn may call the platform's MCP tools. When it may and the deployment names the
    /// server (<c>PlatformSettings:AgentRuntime:McpServerUrl</c>), the runner mints one token for the
    /// turn (<see cref="PlatformMcpToken"/>) and every round of the turn sends it with the server's
    /// address. A continuation carries the same token: it is never taken from a checkpoint.
    /// </summary>
    public bool PlatformTools { get; init; }

    /// <summary>
    /// The consumer's look at each round of the turn that completed: it reads the answer and the
    /// files the agent wrote, and decides whether the agent goes on within the same turn, with a
    /// message of the consumer's own. Null ends the turn on its first answer.
    /// <para>
    /// A further round continues the session of the round before it when the request resumes
    /// sessions; otherwise, or when that session cannot be resumed, it starts fresh with the
    /// turn's message and the consumer's message after it, and the earlier round's files are gone. It runs within what is left of
    /// the budget and deadline of <see cref="Limits"/>, and none starts with less than a
    /// minimum of either left; a retry inside a round is held to the same. A round that fails leaves the turn
    /// with the previous round's answer. The turn's answer is the last completed round's.
    /// </para>
    /// </summary>
    public Func<AgentConversationRound, CancellationToken, Task<AgentConversationRoundReview>>? ReviewRound { get; init; }

    /// <summary>
    /// Puts the consumer's own state back to what <see cref="ReviewRound"/> last saw, for a consumer
    /// whose rounds change more than the answer. Called once, before the turn settles, when a later
    /// round failed or was stopped and the turn keeps the answer of the round before it, so what that
    /// round changed goes with its answer. When a stop interrupted the review of a completed round
    /// instead, the runner reviews that round again, as the last one. Neither is cut short by the
    /// stop. A fault in either settles the turn as any other fault does: Completed with the answer of
    /// an earlier finished round when the turn holds one, otherwise Failed. A turn that a crash or a
    /// fault cuts short can also complete without this being called, so the consumer must keep with
    /// its own state what was reviewed. Null does neither.
    /// </summary>
    public Func<CancellationToken, Task>? ReturnToReviewed { get; init; }

    /// <summary>How many rounds one turn may run, the first included.</summary>
    public int MaxRounds { get; init; } = 1;

    /// <summary>
    /// How the turn's steps are named and how often the live feed refreshes; the settled steps
    /// are named the same way. Null keeps the shared defaults.
    /// </summary>
    public AgentRunLiveActivityOptions? LiveActivity { get; init; }

    /// <summary>
    /// The consumer's last look at a completed answer before the turn stores it: the text it
    /// returns is the answer the turn keeps. Called for each round's answer the turn goes on from, so
    /// a turn cut short later has it, and for the last. Null keeps the answer as the agent wrote it. A fault
    /// here settles the turn Failed, or Completed with the answer of an earlier finished round.
    /// </summary>
    public Func<string, CancellationToken, Task<string>>? SettleAnswer { get; init; }
}

/// <summary>The limits of one message, from the consumer's settings.</summary>
/// <param name="MaxBudgetUsd">The most the message may spend, rounds included.</param>
/// <param name="Deadline">How long the message may run, rounds included.</param>
/// <param name="AdmissionPatience">How long the message waits out capacity refusals before it fails.</param>
/// <param name="Effort">The reasoning effort; null keeps the conversation's.</param>
public sealed record AgentMessageLimits(decimal MaxBudgetUsd, TimeSpan Deadline, TimeSpan AdmissionPatience, string? Effort)
{
    /// <summary>The most agent turns the message may take; null sets none.</summary>
    public int? MaxTurns { get; init; }

    /// <summary>How long the overdue sweep gives the message: its deadline and its wait for admission.</summary>
    public TimeSpan TurnDeadline => Deadline + AdmissionPatience;
}

/// <summary>A completed round of a turn, as <see cref="AgentConversationTurnRequest.ReviewRound"/> sees it.</summary>
/// <param name="Round">The round, counting from one.</param>
/// <param name="IsLastRound">True when no further round can run: the round cap, the budget or the
/// deadline is reached. The review's verdict on it is final.</param>
/// <param name="OutFiles">The files under <c>out/</c> when the round ended, paths without the prefix.</param>
public sealed record AgentConversationRound(
    int Round,
    bool IsLastRound,
    string Answer,
    IReadOnlyList<AgentRunRecarriedFile> OutFiles);

/// <param name="ContinueWith">The message the agent reads next, within the same turn; null ends the turn.</param>
public sealed record AgentConversationRoundReview(string? ContinueWith)
{
    public static AgentConversationRoundReview Finish { get; } = new((string?)null);

    /// <summary>
    /// Documents staged beside the turn's own for the next round, such as the round's work for a
    /// round that has to start fresh. Their names must not collide with the turn's documents.
    /// </summary>
    public IReadOnlyList<AgentRunDocument> Documents { get; init; } = [];

    /// <summary>
    /// True when the round only asked for something, such as more documents, and answered nothing:
    /// its answer is not kept for a turn that a crash or a fault cuts short later.
    /// </summary>
    public bool AnswerIsInterim { get; init; }

    public static AgentConversationRoundReview Continue(string message, IReadOnlyList<AgentRunDocument>? documents = null)
    {
        return new AgentConversationRoundReview(message) { Documents = documents ?? [] };
    }
}

/// <summary>
/// The usage record dimensions of a conversation's spend: recorded per organization and user,
/// under the consumer's usage type, like any workflow run.
/// </summary>
public sealed record AgentConversationBilling(
    UsageType UsageType,
    TokenExecutionContext ExecutionContext,
    string Description)
{
    public string? WorkflowTypeId { get; init; }

    /// <summary>The run the conversation is about, for a consumer whose subject is a run.</summary>
    public string? WorkflowExecutionId { get; init; }
}

/// <param name="ResumedSession">True when the turn continued the previous turn's session.</param>
public sealed record AgentConversationTurnOutcome(
    AgentConversationTurnStatus Status,
    string? AnswerMarkdown,
    decimal CostUsd,
    string? Error,
    bool ResumedSession);
