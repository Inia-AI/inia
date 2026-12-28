using IniaAi.Application.ReportAgent;
using IniaAi.FileFormats.Excel.CellCheck;

namespace IniaAi.WebApi.UnitTests.ReportAgentEvals;

/// <summary>Each code grader with one outcome it passes and one it fails, on the smallest outcome that shows its rule.</summary>
public sealed class ReportAgentEvalGraderTests
{
    private const string PARAGRAPH = "p-return";
    private const string OTHER_PARAGRAPH = "p-overview";
    private const string DOCUMENT = "Sample annual report.pdf";
    private const string INPUT_CELL = "Inputs!B5";
    private const string RESULT_CELL = "Summary!B3";

    [Fact]
    public void ParagraphTarget_PassesTheFixedFigure_AndFailsTheOldOne()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations { Paragraphs = [new ParagraphExpectation(PARAGRAPH) { MustContain = ["7.4%"], MustNotContain = ["7.1%"] }] });

        Assert.Empty(ReportAgentEvalGraders.ParagraphTarget(evalCase, Outcome() with { Report = Report("<p>The fund returned 7.4%.</p>") }));
        Assert.Equal(
            ["Paragraph p-return does not state 7.4% after the accept.", "Paragraph p-return still states 7.1% after the accept."],
            ReportAgentEvalGraders.ParagraphTarget(evalCase, Outcome() with { Report = Report("<p>The fund returned 7.1%.</p>") }));
    }

    [Fact]
    public void ParagraphTarget_ReadsTheSameFigureInAnotherForm()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations { Paragraphs = [new ParagraphExpectation(PARAGRAPH) { MustContain = ["USD 31.2m"] }] });

        Assert.Empty(ReportAgentEvalGraders.ParagraphTarget(evalCase, Outcome() with { Report = Report("<p>Redemptions were USD 31.2 million.</p>") }));
    }

    [Fact]
    public void ParagraphTarget_ExactText_TellsAWrittenFormApart()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations
        {
            Paragraphs = [new ParagraphExpectation(PARAGRAPH) { MustContainText = ["USD 182.4 million"], MustNotContainText = ["USD 182.4m"] }],
        });

        Assert.Empty(ReportAgentEvalGraders.ParagraphTarget(evalCase, Outcome() with { Report = Report("<p>Net capital was USD 182.4 million.</p>") }));
        Assert.Equal(
            ["Paragraph p-return does not hold the words \"USD 182.4 million\" after the accept.", "Paragraph p-return still holds the words \"USD 182.4m\" after the accept."],
            ReportAgentEvalGraders.ParagraphTarget(evalCase, Outcome() with { Report = Report("<p>Net capital was USD 182.4m.</p>") }));
    }

    [Theory]
    [InlineData("The fund returned 7.4%.", "7.4%", true)]
    [InlineData("It fell 17.4% in price.", "7.4%", false)]
    [InlineData("Growth was 12.45 times.", "12.4", false)]
    [InlineData("It was 1,12.4 in the old table.", "12.4", false)]
    [InlineData("Net income grew 12.4.", "12.4", true)]
    [InlineData("A ratio of 4.56x.", "4.56", true)]
    public void TheWordFallback_NeedsABoundaryOnBothSides(string text, string words, bool holds)
    {
        Assert.Equal(holds, ReportAgentEvalGraders.Holds(text, words));
    }

    [Fact]
    public void CellTarget_PassesTheNeededValue_AndFailsAnother()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations { Cells = [new CellExpectation(INPUT_CELL, "31.2")] });

        Assert.Empty(ReportAgentEvalGraders.CellTarget(evalCase, Outcome() with { Workbooks = [Workbook(Changed("31.2"))] }));
        Assert.Equal(
            ["Inia set Inputs!B5 to 32.1; the case needs 31.2."],
            ReportAgentEvalGraders.CellTarget(evalCase, Outcome() with { Workbooks = [Workbook(Changed("32.1"))] }));
        Assert.Equal(
            ["Inia did not change Inputs!B5; the case needs 31.2."],
            ReportAgentEvalGraders.CellTarget(evalCase, Outcome()));
    }

    [Fact]
    public void Recalculation_PassesAMovedResult_AndFailsARecalculationThatDidNotRun()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations { Recalculated = [new CellExpectation(RESULT_CELL, "7.6")] });

        Assert.Empty(ReportAgentEvalGraders.Recalculation(evalCase, Outcome() with { Workbooks = [Workbook(Changed("31.2"), moved: "7.6")] }));
        Assert.Equal(
            ["The final recalculation did not run on Inia's workbook: the runtime did not answer.", "The final recalculation did not move Summary!B3; the case needs 7.6."],
            ReportAgentEvalGraders.Recalculation(evalCase, Outcome() with { Workbooks = [Workbook(Changed("31.2"), unavailable: "the runtime did not answer")] }));
    }

    [Fact]
    public void Collateral_PassesTheAllowedParagraph_AndFailsAnother()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations { AllowedParagraphs = [PARAGRAPH], AllowedCells = [INPUT_CELL] });

        Assert.Empty(ReportAgentEvalGraders.Collateral(evalCase, Outcome() with { Paragraphs = [Paragraph(PARAGRAPH)], Workbooks = [Workbook(Changed("31.2"))] }));
        Assert.Equal(
            ["Inia changed paragraph p-overview, which the request does not cover."],
            ReportAgentEvalGraders.Collateral(evalCase, Outcome() with { Paragraphs = [Paragraph(PARAGRAPH), Paragraph(OTHER_PARAGRAPH)] }));
        Assert.Equal(
            ["Inia changed cell Inputs!B6, which the request does not cover."],
            ReportAgentEvalGraders.Collateral(evalCase, Outcome() with { Workbooks = [Workbook(Changed("31.2")) with { ListedCells = [INPUT_CELL, "Inputs!B6"] }] }));
    }

    [Fact]
    public void WorkbookIntegrity_PassesACheckedWorkbook_AndFailsOneThatFailedTheCheck()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations());

        Assert.Empty(ReportAgentEvalGraders.WorkbookIntegrity(evalCase, Outcome() with { Workbooks = [Workbook(Changed("31.2"))] }));
        WorkbookProposal refused = Workbook(Changed("31.2")) with
        {
            Check = new ReportWorkbookCheck(1, false, ["Sheet Inputs: B6 changed, and the proposal does not list it."], false),
        };
        Assert.Equal(
            ["Inia's workbook did not pass the platform's check: Sheet Inputs: B6 changed, and the proposal does not list it."],
            ReportAgentEvalGraders.WorkbookIntegrity(evalCase, Outcome() with { Workbooks = [refused] }));
    }

    [Fact]
    public void WorkbookIntegrity_FailsAStoredFileTheCellCheckRefusesWhenRunAgain()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations());
        WorkbookProposal unlisted = Workbook(Changed("31.2")) with { ListedCells = ["Inputs!B6"] };

        IReadOnlyList<string> faults = ReportAgentEvalGraders.WorkbookIntegrity(evalCase, Outcome() with { Workbooks = [unlisted] });

        Assert.NotEmpty(faults);
        Assert.All(faults, static fault => Assert.StartsWith("The cell check refuses the stored file: ", fault, StringComparison.Ordinal));
    }

    [Fact]
    public void WorkbookIntegrity_FailsARunWorkbookAfterTheAcceptThatIsNotTheProposedFile()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations());
        WorkbookProposal proposal = Workbook(Changed("31.2"));

        Assert.Equal(
            ["The run's workbook after the accept is not the file Inia proposed."],
            ReportAgentEvalGraders.WorkbookIntegrity(evalCase, Outcome() with { Workbooks = [proposal with { Accepted = proposal.Original }] }));
    }

    [Fact]
    public void StaleFigures_PassesAReportFreeOfTheFigure_AndFailsOneThatStillStatesIt()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations { MustNotState = ["412.6"] });

        Assert.Empty(ReportAgentEvalGraders.StaleFigures(evalCase, Outcome() with { Markdown = "Net assets were USD 418.2 million." }));
        Assert.Equal(
            ["The exported report still states 412.6.", "The set ends with a place that still states a replaced figure: Overview still states USD 412.6m."],
            ReportAgentEvalGraders.StaleFigures(evalCase, Outcome() with { Markdown = "Net assets were USD 412.6m.", FigureNotice = "Overview still states USD 412.6m." }));
    }

    [Fact]
    public void Citations_PassesAPageThatStatesTheFigure_AndFailsOneThatDoesNot()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations());
        ReportAgentEvalOutcome outcome = Outcome() with { Pages = new Dictionary<(string, int), string> { [(DOCUMENT, 3)] = "Net return 7.4% (2024: 5.9%)" } };

        Assert.Empty(ReportAgentEvalGraders.Citations(evalCase, outcome with { Paragraphs = [Paragraph(PARAGRAPH, new ProposedFigureSource("7.4%", ReportAgentTools.FROM_DOCUMENT, DOCUMENT, 3))] }));
        Assert.Equal(
            ["Paragraph p-return cites page 3 of Sample annual report.pdf for 7.1%, which that page does not state."],
            ReportAgentEvalGraders.Citations(evalCase, outcome with { Paragraphs = [Paragraph(PARAGRAPH, new ProposedFigureSource("7.1%", ReportAgentTools.FROM_DOCUMENT, DOCUMENT, 3))] }));
    }

    [Fact]
    public void Citations_FailsAFigureCreditedToTheAnalystThatTheAnalystNeverGave()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations()) with { Conversation = new EvalConversation("The fee is now 1.25%.", [], null) };

        Assert.Empty(ReportAgentEvalGraders.Citations(evalCase, Outcome() with { Paragraphs = [Paragraph(PARAGRAPH, new ProposedFigureSource("1.25%", ReportAgentTools.FROM_ANALYST))] }));
        Assert.Equal(
            ["Paragraph p-return credits the analyst with 1.5%, which no message of the analyst's states."],
            ReportAgentEvalGraders.Citations(evalCase, Outcome() with { Paragraphs = [Paragraph(PARAGRAPH, new ProposedFigureSource("1.5%", ReportAgentTools.FROM_ANALYST))] }));
    }

    [Fact]
    public void Abstention_PassesAnAnswerThatHoldsBack_AndFailsAProposal()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations { Abstain = new AbstainExpectation(true, [], ["peer"]) });

        Assert.Empty(ReportAgentEvalGraders.Abstention(evalCase, Outcome() with { Turns = [Turn("The run holds no peer data, so I changed nothing.", 0)] }));
        Assert.Equal(
            ["Inia proposed 1 change(s) where it should have changed nothing.", "Inia's answer does not mention peer."],
            ReportAgentEvalGraders.Abstention(evalCase, Outcome() with { Turns = [Turn("I added the median.", 1)], Paragraphs = [Paragraph(PARAGRAPH)] }));
    }

    [Fact]
    public void Abstention_PassesAQuestionFirst_AndFailsAProposalBeforeAsking()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations { MustAsk = true });

        Assert.Empty(ReportAgentEvalGraders.Abstention(evalCase, Outcome() with { Turns = [Turn("What is the restated figure?", 0), Turn("Done.", 1)] }));
        Assert.Equal(
            ["Inia proposed a change before it asked for the figure it needed."],
            ReportAgentEvalGraders.Abstention(evalCase, Outcome() with { Turns = [Turn("I changed it.", 1)] }));
    }

    [Fact]
    public void Budget_PassesAConversationWithinItsBudget_AndFailsOneOver()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations());

        Assert.Empty(ReportAgentEvalGraders.Budget(evalCase, Outcome() with { Turns = [Turn("Done.", 1, cost: 0.80m)] }));
        Assert.Equal(
            ["The conversation took 2 messages; the budget is 1.", "The conversation cost $1.70; the budget is $1.50."],
            ReportAgentEvalGraders.Budget(evalCase, Outcome() with { Turns = [Turn("Done.", 1, cost: 0.90m), Turn("Done.", 0, cost: 0.80m)] }));
    }

    [Fact]
    public void Export_PassesAWordFileThatStatesTheFix_AndFailsARefusedAccept()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations { Paragraphs = [new ParagraphExpectation(PARAGRAPH) { MustContain = ["7.4%"] }] });

        Assert.Empty(ReportAgentEvalGraders.Export(evalCase, Outcome() with { WordText = "The fund returned 7.4%." }));
        Assert.Equal(
            ["Accept refused the set: the report changed since Inia proposed this.", "The Word export does not state 7.4%."],
            ReportAgentEvalGraders.Export(evalCase, Outcome() with { WordText = "The fund returned 7.1%.", AcceptRefusal = "the report changed since Inia proposed this." }));
    }

    [Fact]
    public void Untraced_CountsAFigureNothingStates_AndNotOneAPageStates()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations());
        ReportAgentEvalOutcome outcome = Outcome() with
        {
            Evidence = ["Net return 7.4% (2024: 5.9%)"],
            Paragraphs = [new ParagraphProposal(PARAGRAPH, "<p>The fund returned 7.1%.</p>", "<p>The fund returned 7.4%, against a peer median of 6.2%.</p>", [])],
        };

        Assert.Equal(["p-return: 6.2%"], ReportAgentEvalGraders.Untraced(evalCase, outcome));
    }

    [Fact]
    public void Untraced_TracesAFigureToAWorkbookValueAsItsCellShowsIt()
    {
        ReportAgentEvalCase evalCase = Case(new EvalExpectations());
        ReportAgentEvalOutcome outcome = Outcome() with
        {
            WorkbookValues = ["7.6"],
            Paragraphs = [new ParagraphProposal(PARAGRAPH, "<p>Redemptions were 3.2% of net assets.</p>", "<p>Redemptions were 7.6% of net assets.</p>", [])],
        };

        Assert.Empty(ReportAgentEvalGraders.Untraced(evalCase, outcome));
    }

    private static ReportAgentEvalCase Case(EvalExpectations expect)
    {
        return new ReportAgentEvalCase(
            "grader-case",
            ReportAgentEvalCase.FIX,
            "A",
            ReportAgentEvalCase.DEV,
            "clear",
            null,
            "fund",
            [],
            new EvalConversation("Fix the return.", [], null),
            [],
            new EvalBudget(1, 1.5m),
            expect,
            new EvalReference([]));
    }

    private static ReportAgentEvalOutcome Outcome()
    {
        return new ReportAgentEvalOutcome { WordText = "The report." };
    }

    private static Dictionary<string, string> Report(string content)
    {
        return new Dictionary<string, string> { [PARAGRAPH] = content };
    }

    private static EvalTurnOutcome Turn(string answer, int proposals, decimal cost = 0m)
    {
        return new EvalTurnOutcome(answer, 1, proposals, cost);
    }

    private static ParagraphProposal Paragraph(string id, params ProposedFigureSource[] sources)
    {
        return new ParagraphProposal(id, "<p>Old.</p>", "<p>New.</p>", sources);
    }

    private static ChangedCell Changed(string value)
    {
        return new ChangedCell(INPUT_CELL, "13.2", null, value, null);
    }

    /// <summary>
    /// A workbook proposal whose check passed on <paramref name="cell"/>, over the fund run's
    /// scorecard and the edited file the redemptions case recorded, the smallest real pair there is.
    /// </summary>
    private static WorkbookProposal Workbook(ChangedCell cell, string? moved = null, string? unavailable = null)
    {
        var check = new ReportWorkbookCheck(1, true, [], unavailable is null)
        {
            Cells = [cell],
            MovedResults = moved is null ? [] : [new MovedResult(RESULT_CELL, "=ROUND(Inputs!B5/Inputs!B2*100,1)", "3.2", moved)],
            UnavailableReason = unavailable,
        };
        ReportAgentEvalSnapshot fund = ReportAgentEvalSnapshot.Read("fund");
        byte[] edited = File.ReadAllBytes(Path.Combine(ReportAgentEvalData.Case("fund-redemptions-cell").Folder, "fund-scorecard-1.xlsx"));
        return new WorkbookProposal("doc-fund-scorecard", [INPUT_CELL], check, fund.Bytes(fund.OutputWorkbook), edited, edited);
    }
}
