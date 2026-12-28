using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ErrorOr;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// A case's reference answer replayed through the product with no runtime and no model: each
/// recorded tool call goes through the MCP route's own entry (<see cref="ReportAgentToolCalls"/>),
/// each round ends at the figure gate (<see cref="ReportFigureGate"/>) with the round's recorded
/// out/ files, so the workbook gate runs the cell check and the final recalculation (served from
/// the case's recordings), and the gate must send back exactly the findings the case recorded.
/// Then the analyst accepts the set and the report is exported, and the outcome goes to the
/// graders. A product change that breaks any of these steps turns the replay red.
/// </summary>
internal static partial class ReportAgentEvalReplay
{
    public static async Task<ReportAgentEvalReplayed> RunAsync(ReportAgentEvalCase evalCase, CancellationToken cancellationToken)
    {
        ReportAgentEvalSnapshot snapshot = ReportAgentEvalSnapshot.Read(evalCase.Snapshot);
        await using ReportAgentEvalHost host = ReportAgentEvalHost.ForReplay(evalCase);
        await host.ImportAsync(snapshot, cancellationToken);
        string conversationId = await StartConversationAsync(host, snapshot, cancellationToken);

        List<string> faults = [];
        List<EvalTurnOutcome> turns = [];
        for (int number = 1; number <= evalCase.Reference.Turns.Count; number++)
        {
            ReferenceTurn turn = evalCase.Reference.Turns[number - 1];
            string turnId = await AddTurnAsync(host, conversationId, number, turn.Message, cancellationToken);
            using IServiceScope turnScope = host.Services.CreateScope();
            ReportFigureGate gate = turnScope.ServiceProvider.GetRequiredService<ReportFigureGate>();
            var caller = new ReportAgentToolCaller(ReportAgentEvalHost.USER_ID, snapshot.ExecutionId, conversationId, turnId, ReportAgentConversation.PURPOSE);
            int rounds = 0;
            for (int index = 0; index < turn.Rounds.Count; index++)
            {
                ReferenceRound round = turn.Rounds[index];
                rounds = index + 1;
                foreach (ReferenceCall call in round.Calls)
                {
                    faults.AddRange(await CallAsync(host, caller, call, cancellationToken));
                }

                AgentConversationRoundReview review = await gate.ReviewAsync(
                    await TurnAsync(host, turnId, cancellationToken),
                    snapshot.OrganizationId,
                    snapshot.ExecutionId,
                    new AgentConversationRound(rounds, rounds == ReportFigureGate.MAX_ROUNDS, round.Answer, OutFiles(evalCase, round)),
                    cancellationToken);
                faults.AddRange(Compare(number, rounds, round, review, roundsRecorded: turn.Rounds.Count));
                if (review.ContinueWith is null)
                {
                    break;
                }
            }

            string answer = ReportFigureGate.WithoutKeepLines(turn.Rounds[rounds - 1].Answer);
            int proposals = await CompleteTurnAsync(host, turnId, answer, cancellationToken);
            turns.Add(new EvalTurnOutcome(answer, rounds, proposals, CostUsd: 0m));
        }

        RecordedRecalculations recalculations = host.Recalculations!;
        faults.AddRange(recalculations.Unmatched);
        if (recalculations.Answered != recalculations.Recorded)
        {
            faults.Add($"The case records {recalculations.Recorded} recalculation(s), and the replay asked for {recalculations.Answered}.");
        }

        ReportAgentEvalOutcome outcome = await ReportAgentEvalCollector.CollectAsync(host, evalCase, snapshot, turns, cancellationToken);
        return new ReportAgentEvalReplayed(faults, outcome, ReportAgentEvalGraders.Grade(evalCase, outcome));
    }

    /// <summary>The round's recorded files under out/, as the runtime hands them back.</summary>
    private static IReadOnlyList<AgentRunRecarriedFile> OutFiles(ReportAgentEvalCase evalCase, ReferenceRound round)
    {
        return [.. round.OutFiles.Select(file =>
        {
            byte[] content = File.ReadAllBytes(Path.Combine(evalCase.Folder, file.File));
            return new AgentRunRecarriedFile(file.Path, content, Convert.ToHexStringLower(SHA256.HashData(content)));
        })];
    }

    /// <summary>
    /// The gate sent back exactly the findings the round recorded: the set of its <c>[F1]</c> and
    /// <c>[W1]</c> lines equals the recorded lines, word for word. It ends the turn after the reference's last round
    /// and not before.
    /// </summary>
    private static IEnumerable<string> Compare(int turn, int round, ReferenceRound recorded, AgentConversationRoundReview review, int roundsRecorded)
    {
        string where = $"Turn {turn}, round {round}";
        if (review.ContinueWith is null)
        {
            if (recorded.GateFindings.Count > 0)
            {
                yield return $"{where}: the gate ended the turn, and the reference expects it to send {string.Join(" ", recorded.GateFindings)}";
            }
            else if (round < roundsRecorded)
            {
                yield return $"{where}: the gate ended the turn, and the reference records {roundsRecorded} rounds.";
            }

            yield break;
        }

        List<string> sent = FindingLines(review.ContinueWith);
        foreach (string missing in recorded.GateFindings.Except(sent, StringComparer.Ordinal))
        {
            yield return $"{where}: the gate did not send the recorded finding {missing}";
        }

        foreach (string extra in sent.Except(recorded.GateFindings, StringComparer.Ordinal))
        {
            yield return $"{where}: the gate sent a finding the reference does not record: {extra}";
        }

        if (round == roundsRecorded)
        {
            yield return $"{where}: the gate sent another round, and the reference records none after this one.";
        }
    }

    /// <summary>The finding lines of a gate's message, the figure check's, which start <c>[F1]</c>, and the workbook check's, which start <c>[W1]</c>.</summary>
    public static List<string> FindingLines(string message)
    {
        return [.. message.Split('\n').Select(static line => line.Trim()).Where(static line => FindingLine().IsMatch(line))];
    }

    [GeneratedRegex(@"^\[[FW][0-9]+\] ")]
    private static partial Regex FindingLine();

    private static async Task<IEnumerable<string>> CallAsync(ReportAgentEvalHost host, ReportAgentToolCaller caller, ReferenceCall call, CancellationToken cancellationToken)
    {
        using IServiceScope scope = host.Services.CreateScope();
        ErrorOr<ReportAgentToolAnswer> answer = await scope.ServiceProvider.GetRequiredService<ReportAgentToolCalls>()
            .CallAsync(caller, call.Tool, call.Arguments, cancellationToken);
        if (answer.IsError)
        {
            return [$"The reference call to {call.Tool} was refused as a protocol error: {answer.FirstError.Description}"];
        }

        return answer.Value.IsError ? [$"The reference call to {call.Tool} was refused: {answer.Value.Text}"] : [];
    }

    private static async Task<string> StartConversationAsync(ReportAgentEvalHost host, ReportAgentEvalSnapshot snapshot, CancellationToken cancellationToken)
    {
        using IServiceScope scope = host.Services.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        var conversation = new AgentConversation
        {
            OrganizationId = snapshot.OrganizationId,
            UserId = ReportAgentEvalHost.USER_ID,
            Purpose = ReportAgentConversation.PURPOSE,
            SubjectId = snapshot.ExecutionId,
            ModelId = host.Model,
        };
        _ = context.AgentConversations.Add(conversation);
        _ = await context.SaveChangesAsync(cancellationToken);
        return conversation.Id;
    }

    private static async Task<string> AddTurnAsync(ReportAgentEvalHost host, string conversationId, int number, string message, CancellationToken cancellationToken)
    {
        using IServiceScope scope = host.Services.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        var turn = new AgentConversationTurn
        {
            ConversationId = conversationId,
            UserId = ReportAgentEvalHost.USER_ID,
            Number = number,
            UserMessage = message,
            ModelId = host.Model,
            Status = AgentConversationTurnStatus.Running,
            StartedAt = DateTime.UtcNow,
        };
        _ = context.AgentConversationTurns.Add(turn);
        _ = await context.SaveChangesAsync(cancellationToken);
        return turn.Id;
    }

    private static async Task<AgentConversationTurn> TurnAsync(ReportAgentEvalHost host, string turnId, CancellationToken cancellationToken)
    {
        using IServiceScope scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().AgentConversationTurns.AsNoTracking()
            .SingleAsync(row => row.Id == turnId, cancellationToken);
    }

    /// <summary>Ends the turn as the runner would, and counts the changes it proposed.</summary>
    private static async Task<int> CompleteTurnAsync(ReportAgentEvalHost host, string turnId, string answer, CancellationToken cancellationToken)
    {
        using IServiceScope scope = host.Services.CreateScope();
        UserDataDbContext context = scope.ServiceProvider.GetRequiredService<UserDataDbContext>();
        _ = await context.AgentConversationTurns.Where(row => row.Id == turnId).ExecuteUpdateAsync(
            update => update
                .SetProperty(static row => row.Status, AgentConversationTurnStatus.Completed)
                .SetProperty(static row => row.AnswerMarkdown, answer)
                .SetProperty(static row => row.CompletedAt, DateTime.UtcNow),
            cancellationToken);
        return await context.ReportProposalItems.CountAsync(row => row.TurnId == turnId, cancellationToken);
    }
}

/// <param name="Faults">Where the product no longer does what the reference recorded: a refused call, a gate that sends other findings, a recalculation not asked for.</param>
internal sealed record ReportAgentEvalReplayed(IReadOnlyList<string> Faults, ReportAgentEvalOutcome Outcome, ReportAgentEvalGrade Grade);
