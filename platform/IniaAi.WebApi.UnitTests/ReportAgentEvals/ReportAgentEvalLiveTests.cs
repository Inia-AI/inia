using System.Diagnostics;
using System.Globalization;
using ErrorOr;
using IniaAi.Application.Common.Dispatching;
using IniaAi.Application.ReportAgent;
using IniaAi.Common.Interfaces.Services.AgentRuntime;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Testing;
using IniaAi.Testing.XunitAttributes;
using IniaAi.WebApi.Contracts.Requests.WorkflowReports;
using IniaAi.WebApi.Contracts.Responses.WorkflowReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// The eval set against a live agent runtime and model, billed, so it runs only with the paid-API
/// opt-in, its own opt-in (<c>INIA_TEST_REPORT_AGENT_EVALS=1</c>) and a runtime address
/// (<c>INIA_TEST_AGENT_RUNTIME</c>), and never in CI. Each case runs as the analyst would meet
/// it: the case's run in a fresh database, the analyst's message, Inia's turn on the runtime
/// calling this host's tools over MCP, the scripted reply when Inia asks, then Accept, the Word
/// export and the same graders as the replay. <see cref="ReportAgentEvalReport"/> writes each
/// case's result and the run's summary, with a baseline stamp to check in.
/// </summary>
public sealed class ReportAgentEvalLiveTests(ReportAgentEvalReport report, ITestOutputHelper output)
    : IClassFixture<ReportAgentEvalReport>
{
    private const string EVALS_ENV = "INIA_TEST_REPORT_AGENT_EVALS";
    private const string RUNTIME_ENV = "INIA_TEST_AGENT_RUNTIME";
    private const string MODEL_ENV = "INIA_TEST_REPORT_AGENT_EVAL_MODEL";
    private const string CASES_ENV = "INIA_TEST_REPORT_AGENT_EVAL_CASES";
    private const string MCP_HOST_ENV = "INIA_TEST_REPORT_AGENT_MCP_HOST";
    private const string MCP_PORT_ENV = "INIA_TEST_REPORT_AGENT_MCP_PORT";
    private const string OPTED_IN = "1";
    private const string BEDROCK_PREFIX = "us.anthropic.";
    private const string DEFAULT_MCP_HOST = "host.docker.internal";
    private const int DEFAULT_MCP_PORT = 5791;
    private const string QUESTION_MARK = "?";

    private static readonly TimeSpan _turnTimeout = TimeSpan.FromMinutes(16);

    /// <summary>The lookups this host cannot answer: it holds no service or key for them.</summary>
    private static readonly string[] _unansweredTools = [ReportAgentTools.FX_RATE, ReportAgentTools.MARKET_DATA];

    /// <summary>The model a run measures unless <see cref="MODEL_ENV"/> names another: Inia's own, in the form a runtime on Bedrock runs.</summary>
    internal static string DefaultModel { get; } = BEDROCK_PREFIX + ReportAgentEvalBaseline.IniaModel;

    public static TheoryData<string> CaseIds => ReportAgentEvalData.CaseIds();

    [PaidApiTheory("Inia on a live agent runtime, at most about $0.60 a case on Sonnet 5.5, about $12 for the 20 cases it runs (up to $32)")]
    [MemberData(nameof(CaseIds))]
    public async Task Inia_HandlesTheCase(string caseId)
    {
        ReportAgentEvalCase evalCase = ReportAgentEvalData.Case(caseId);
        (string runtime, string model, string mcpHost, int mcpPort) = RequireLive(evalCase);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        ReportAgentEvalSnapshot snapshot = ReportAgentEvalSnapshot.Read(evalCase.Snapshot);
        var clock = Stopwatch.StartNew();
        List<string> faults = [];
        ReportAgentEvalOutcome? outcome = null;
        ReportAgentEvalGrade? grade = null;
        string runtimeVersion = string.Empty;

        await using ReportAgentEvalHost host = await ReportAgentEvalHost.StartLiveAsync(runtime, model, mcpHost, mcpPort, onEveryAddress: true, cancellationToken);
        try
        {
            ErrorOr<AgentRuntimeEnvironment> environment = await host.Services.GetRequiredService<IAgentRuntimeClient>().GetEnvironmentAsync(cancellationToken);
            runtimeVersion = environment.IsError ? string.Empty : environment.Value.RuntimeVersion;
            await host.ImportAsync(snapshot, cancellationToken);
            List<EvalTurnOutcome> turns = await ConverseAsync(host, evalCase, snapshot, faults, cancellationToken);
            outcome = await ReportAgentEvalCollector.CollectAsync(host, evalCase, snapshot, turns, cancellationToken);
            grade = ReportAgentEvalGraders.Grade(evalCase, outcome);
            faults.AddRange(grade.Sentences);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            faults.Add($"The case threw {exception.GetType().Name}: {exception.Message}");
        }
        finally
        {
            clock.Stop();
            var result = new ReportAgentEvalResult(
                evalCase.Id,
                evalCase.Kind,
                evalCase.CorrectionClass,
                evalCase.IsHeldOut,
                evalCase.WantsAChange,
                model,
                runtimeVersion,
                faults.Count == 0,
                grade?.HasCollateral ?? false,
                grade?.Untraced ?? [],
                faults,
                outcome?.CostUsd ?? 0m,
                Math.Round(clock.Elapsed.TotalSeconds, 1),
                outcome?.Turns.Count ?? 0);
            report.Record(result);
            output.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0}: {1} ${2:0.000} {3}s", result.CaseId, result.Passed ? "pass" : "FAIL", result.CostUsd, result.Seconds));
        }

        Assert.True(faults.Count == 0, string.Join(Environment.NewLine, faults));
    }

    /// <summary>
    /// The analyst's side of the conversation: the case's message, then, while Inia asks a
    /// question and proposes nothing, the scripted reply, up to the case's message budget.
    /// </summary>
    private static async Task<List<EvalTurnOutcome>> ConverseAsync(
        ReportAgentEvalHost host,
        ReportAgentEvalCase evalCase,
        ReportAgentEvalSnapshot snapshot,
        List<string> faults,
        CancellationToken cancellationToken)
    {
        ISender sender = host.Services.GetRequiredService<ISender>();
        string conversationId = (await sender.Send(
            new StartReportAgentConversationCommand(snapshot.OrganizationId, ReportAgentEvalHost.USER_ID, snapshot.ExecutionId), cancellationToken)).Value.Id;
        List<EvalTurnOutcome> turns = [];
        string? message = evalCase.Conversation.Say;
        while (message is not null && turns.Count < evalCase.Budget.MaxTurns)
        {
            ErrorOr<ReportAgentTurnDto> sent = await sender.Send(
                new SendReportAgentMessageCommand(
                    snapshot.OrganizationId, ReportAgentEvalHost.USER_ID, snapshot.ExecutionId, conversationId, new SendReportAgentMessageRequest { Message = message }),
                cancellationToken);
            if (sent.IsError)
            {
                faults.Add($"The platform refused the analyst's message: {sent.FirstError.Description}");
                break;
            }

            AgentConversationTurn turn = await SettledAsync(host, sent.Value.Id, cancellationToken);
            int proposals = await ProposalsAsync(host, turn.Id, cancellationToken);
            turns.Add(new EvalTurnOutcome(turn.AnswerMarkdown ?? string.Empty, turn.RunCount, proposals, turn.CostUsd));
            if (turn.Status != AgentConversationTurnStatus.Completed)
            {
                faults.Add($"Turn {turn.Number} ended {turn.Status}.");
                break;
            }

            message = proposals == 0 && (turn.AnswerMarkdown ?? string.Empty).Contains(QUESTION_MARK, StringComparison.Ordinal)
                ? evalCase.ReplyTo(turn.AnswerMarkdown!)
                : null;
        }

        return turns;
    }

    private static async Task<AgentConversationTurn> SettledAsync(ReportAgentEvalHost host, string turnId, CancellationToken cancellationToken)
    {
        AgentConversationTurn? settled = null;
        await Eventually.UntilAsync(
            () =>
            {
                using IServiceScope scope = host.Services.CreateScope();
                AgentConversationTurn turn = scope.ServiceProvider.GetRequiredService<UserDataDbContext>().AgentConversationTurns.AsNoTracking().Single(row => row.Id == turnId);
                settled = turn.Status.IsInFlight() ? null : turn;
                return settled is not null;
            },
            "Inia's turn to end",
            _turnTimeout,
            cancellationToken);
        return settled!;
    }

    private static async Task<int> ProposalsAsync(ReportAgentEvalHost host, string turnId, CancellationToken cancellationToken)
    {
        using IServiceScope scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserDataDbContext>().ReportProposalItems.CountAsync(row => row.TurnId == turnId, cancellationToken);
    }

    private static (string Runtime, string Model, string McpHost, int McpPort) RequireLive(ReportAgentEvalCase evalCase)
    {
        if (Environment.GetEnvironmentVariable(EVALS_ENV) != OPTED_IN)
        {
            Assert.Skip($"Set {EVALS_ENV}={OPTED_IN} to run the report agent evals.");
        }

        string? runtime = Environment.GetEnvironmentVariable(RUNTIME_ENV);
        if (string.IsNullOrWhiteSpace(runtime))
        {
            Assert.Skip($"Set {RUNTIME_ENV} to a running agent-runtime base URL to run the report agent evals.");
        }

        string? cases = Environment.GetEnvironmentVariable(CASES_ENV);
        if (!string.IsNullOrWhiteSpace(cases) && !cases.Split(',', StringSplitOptions.TrimEntries).Contains(evalCase.Id, StringComparer.Ordinal))
        {
            Assert.Skip($"{evalCase.Id} is not in {CASES_ENV}.");
        }

        List<string> missing = [.. evalCase.RequiresTools.Where(static tool => _unansweredTools.Contains(tool) || !ReportAgentTools.All.Any(offered => offered.Name == tool))];
        if (missing.Count > 0)
        {
            Assert.Skip($"{evalCase.Id} needs {string.Join(", ", missing)}, which this host cannot answer.");
        }

        string? model = Environment.GetEnvironmentVariable(MODEL_ENV);
        string? mcpHost = Environment.GetEnvironmentVariable(MCP_HOST_ENV);
        int mcpPort = int.TryParse(Environment.GetEnvironmentVariable(MCP_PORT_ENV), NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) ? port : DEFAULT_MCP_PORT;
        return (runtime, string.IsNullOrWhiteSpace(model) ? DefaultModel : model, string.IsNullOrWhiteSpace(mcpHost) ? DEFAULT_MCP_HOST : mcpHost, mcpPort);
    }
}
