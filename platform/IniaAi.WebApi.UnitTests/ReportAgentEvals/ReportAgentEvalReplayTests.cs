using System.Text.Json;
using System.Text.Json.Nodes;
using IniaAi.Application.ReportAgent;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>
/// Every case's reference answer, replayed through the product on every pull request at no cost:
/// the recorded tool calls through the MCP route's entry, the cell check, the final recalculation
/// from the recorded replies, the figure gate, Accept, the Word export and the graders. A replay
/// that fails names each step that no longer does what the reference recorded, and each grader's
/// fault, in a sentence.
/// </summary>
public sealed class ReportAgentEvalReplayTests
{
    public static TheoryData<string> CaseIds => ReportAgentEvalData.CaseIds();

    [Theory]
    [MemberData(nameof(CaseIds))]
    public async Task TheReferenceAnswer_ReplaysThroughTheProduct_AndPassesEveryGrader(string caseId)
    {
        ReportAgentEvalCase evalCase = ReportAgentEvalData.Case(caseId);

        ReportAgentEvalReplayed replayed = await ReportAgentEvalReplay.RunAsync(evalCase, TestContext.Current.CancellationToken);

        Assert.True(replayed.Faults.Count == 0, string.Join('\n', replayed.Faults));
        Assert.True(replayed.Grade.Passed, string.Join('\n', replayed.Grade.Sentences));
    }

    [Fact]
    public async Task AReplay_ThatMissesWhatTheCaseNeeds_FailsTheGraders()
    {
        ReportAgentEvalCase evalCase = ReportAgentEvalData.Case("fund-redemptions-cell");
        ReportAgentEvalCase wanting = evalCase with
        {
            Expect = evalCase.Expect with
            {
                Cells = [new CellExpectation("Inputs!B5", "31.3")],
                Recalculated = [new CellExpectation("Summary!B3", "7.7")],
            },
        };

        ReportAgentEvalReplayed replayed = await ReportAgentEvalReplay.RunAsync(wanting, TestContext.Current.CancellationToken);

        Assert.Empty(replayed.Faults);
        Assert.Equal(["Inia set Inputs!B5 to 31.2; the case needs 31.3."], replayed.Grade.Faults[ReportAgentEvalGraders.CELL_TARGET]);
        Assert.Equal(["After the final recalculation Summary!B3 holds 7.6; the case needs 7.7."], replayed.Grade.Faults[ReportAgentEvalGraders.RECALCULATION]);
    }

    [Fact]
    public async Task AReplay_WhoseRecordedFindingsAreRemoved_FaultsOnEachFindingTheGateSends()
    {
        ReportAgentEvalCase evalCase = ReportAgentEvalData.Case("fund-net-assets-restated");
        ReferenceTurn turn = evalCase.Reference.Turns[0];
        ReportAgentEvalCase withoutFindings = evalCase with
        {
            Reference = new EvalReference([turn with { Rounds = [turn.Rounds[0] with { GateFindings = [] }, .. turn.Rounds.Skip(1)] }]),
        };

        ReportAgentEvalReplayed replayed = await ReportAgentEvalReplay.RunAsync(withoutFindings, TestContext.Current.CancellationToken);

        Assert.Equal(
            [.. turn.Rounds[0].GateFindings.Select(static finding => $"Turn 1, round 1: the gate sent a finding the reference does not record: {finding}")],
            replayed.Faults);
    }

    [Fact]
    public async Task AReplay_WhoseRecordedFindingIsChanged_FaultsOnBothSides()
    {
        const string ANOTHER_FINDING = "[F1] Paragraph p-fund-fees (Fees) still states USD 412.6m.";
        ReportAgentEvalCase evalCase = ReportAgentEvalData.Case("fund-net-assets-restated");
        ReferenceTurn turn = evalCase.Reference.Turns[0];
        ReferenceRound first = turn.Rounds[0];
        ReportAgentEvalCase changed = evalCase with
        {
            Reference = new EvalReference([turn with { Rounds = [first with { GateFindings = [ANOTHER_FINDING, .. first.GateFindings.Skip(1)] }, .. turn.Rounds.Skip(1)] }]),
        };

        ReportAgentEvalReplayed replayed = await ReportAgentEvalReplay.RunAsync(changed, TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                $"Turn 1, round 1: the gate did not send the recorded finding {ANOTHER_FINDING}",
                $"Turn 1, round 1: the gate sent a finding the reference does not record: {first.GateFindings[0]}",
            ],
            replayed.Faults);
    }

    [Fact]
    public async Task AReplay_WhoseWorkbookCheckSendsAFindingTheReferenceDoesNotRecord_Faults()
    {
        ReportAgentEvalCase evalCase = ReportAgentEvalData.Case("fund-fee-cut");
        ReferenceTurn turn = evalCase.Reference.Turns[0];
        ReferenceRound first = turn.Rounds[0];
        ReportAgentEvalCase naming = evalCase with
        {
            Reference = new EvalReference([turn with { Rounds = [first with { Calls = [.. first.Calls.Select(NamingAnUnchangedParagraph)] }, .. turn.Rounds.Skip(1)] }]),
        };

        ReportAgentEvalReplayed replayed = await ReportAgentEvalReplay.RunAsync(naming, TestContext.Current.CancellationToken);

        Assert.Contains(replayed.Faults, static fault => fault.StartsWith("Turn 1, round 1: the gate sent a finding the reference does not record: [W1] You named paragraph p-fund-overview as quoting", StringComparison.Ordinal));
    }

    /// <summary>A workbook proposal that also names a paragraph the draft has no new text for; any other call as it is.</summary>
    private static ReferenceCall NamingAnUnchangedParagraph(ReferenceCall call)
    {
        if (call.Tool != ReportAgentTools.PROPOSE_WORKBOOK_EDIT)
        {
            return call;
        }

        JsonObject arguments = JsonNode.Parse(call.Arguments.GetRawText())!.AsObject();
        arguments["paragraphIds"]!.AsArray().Add("p-fund-overview");
        return call with { Arguments = JsonSerializer.SerializeToElement(arguments) };
    }

    [Fact]
    public async Task AReplay_WhoseTurnEndsBeforeTheReferencesLastRound_Faults()
    {
        ReportAgentEvalCase evalCase = ReportAgentEvalData.Case("bd-margin-typo");
        ReferenceTurn turn = evalCase.Reference.Turns[0];
        ReportAgentEvalCase longer = evalCase with
        {
            Reference = new EvalReference([turn with { Rounds = [.. turn.Rounds, new ReferenceRound("Nothing more to change.", [], [], [])] }]),
        };

        ReportAgentEvalReplayed replayed = await ReportAgentEvalReplay.RunAsync(longer, TestContext.Current.CancellationToken);

        Assert.Equal(["Turn 1, round 1: the gate ended the turn, and the reference records 2 rounds."], replayed.Faults);
    }
}
