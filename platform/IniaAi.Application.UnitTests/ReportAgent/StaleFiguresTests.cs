using IniaAi.Application.ReportAgent;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>
/// The stale-text check on a fixture report, through the citations engine's matcher: which figures
/// a change replaces, which places still state one, and the one sentence the analyst reads.
/// </summary>
public sealed class StaleFiguresTests
{
    private const string CHANGED = "p-changed";
    private const string RATIO_OLD = "<p>The capital ratio was <fact id=\"c1\">18.4%</fact> at year end.</p>";
    private const string RATIO_NEW = "<p>The capital ratio was 18.0% at year end.</p>";

    private static readonly ReportTextPlace _changed = Paragraph(CHANGED, "Capital adequacy · Ratio", RATIO_OLD);

    public static TheoryData<string, string, bool> Matches => new()
    {
        { "18.4%", "The ratio of 18.4% clears the minimum.", true },
        { "18.4%", "<p>It stood at <fact id=\"c2\">18.4%</fact>.</p>", true },
        { "18.4%", "A ratio of **18.4%** last year.", true },
        { "18.4%", "The ratio (18.4%) held.", true },
        { "18.4%", "The ratio was 18.40%.", true },
        { "18.4%", "The ratio was about 18%.", false },
        { "18.4%", "The ratio fell by -18.4%.", false },
        { "18.4%", "See note 18.4 for the rule.", false },
        { "18.4%", "The ratio was 118.4%.", false },
        { "$412.6m", "Net capital was $412.6 million.", true },
        { "$412.6m", "Net capital was $412.6m.", true },
        { "$412.6m", "Net capital was $412m.", false },
        { "$412.6m", "Net capital was 412.6 tonnes.", false },
    };

    [Theory]
    [MemberData(nameof(Matches))]
    public void APlace_IsFound_OnlyWhenItStatesTheReplacedFigure(string figure, string text, bool found)
    {
        string oldText = $"<p>The figure was {figure}.</p>";
        List<StaleFigure> stale = StaleFigures.Find(
            [Paragraph(CHANGED, "Changed", oldText), Paragraph("p-other", "Other", text)],
            [new TextChange(CHANGED, oldText, "<p>The figure was revised.</p>")]);

        Assert.Equal(found, stale.Any(static place => place.ParagraphId == "p-other"));
    }

    [Fact]
    public void AFigureInThreeParagraphsAndOneTable_IsFoundInAllFour_AndAboutEighteenIsNot()
    {
        List<ReportTextPlace> report =
        [
            _changed,
            Paragraph("p-summary", "Summary · Overview", "<p>Capital stood at a ratio of 18.4%, well above the minimum.</p>"),
            Paragraph("p-ratios", "Capital adequacy · Trend", "The ratio moved from 17.9% to **18.4%** over the year."),
            Paragraph("p-risk", "Risk · Capital", "<ul><li>Capital ratio: <fact id=\"c9\">18.4%</fact></li></ul>"),
            Paragraph("p-rounded", "Risk · Outlook", "<p>The ratio of about 18% leaves room to grow.</p>"),
            new ReportTextPlace("t-ratios", "the table in Capital adequacy · Key ratios", true, ["Capital ratio", "18.4%", "17.9%"]),
        ];

        List<StaleFigure> stale = StaleFigures.Find(report, [new TextChange(CHANGED, RATIO_OLD, RATIO_NEW)]);

        Assert.Equal(["p-summary", "p-ratios", "p-risk", "t-ratios"], stale.Select(static place => place.ParagraphId));
        Assert.All(stale, static place => Assert.Equal("18.4%", place.Figure));
        Assert.Equal([false, false, false, true], stale.Select(static place => place.IsTable));
    }

    [Fact]
    public void TheChangedParagraph_IsReadWithItsNewText_SoAnotherChangeInTheSetCanStillStateIt()
    {
        string otherOld = "<p>The ratio of 18.4% exceeds the peer median.</p>";
        List<ReportTextPlace> report = [_changed, Paragraph("p-peer", "Peers", otherOld)];

        List<StaleFigure> leftInTheSet = StaleFigures.Find(report, [new TextChange(CHANGED, RATIO_OLD, RATIO_NEW), new TextChange("p-peer", otherOld, "<p>The ratio of 18.4% beats the peer median.</p>")]);
        List<StaleFigure> fixedInTheSet = StaleFigures.Find(report, [new TextChange(CHANGED, RATIO_OLD, RATIO_NEW), new TextChange("p-peer", otherOld, "<p>The ratio of 18.0% exceeds the peer median.</p>")]);

        Assert.Equal("p-peer", Assert.Single(leftInTheSet).ParagraphId);
        Assert.Empty(fixedInTheSet);
    }

    [Theory]
    [InlineData("<p>The ratio was 18.4% in 2024.</p>", "<p>The ratio was 18.4%, as reported in 2024.</p>")]
    [InlineData("<p>In 2024 the ratio held.</p>", "<p>In 2025 the ratio held.</p>")]
    [InlineData("<p>See note 12 of the accounts.</p>", "<p>See note 14 of the accounts.</p>")]
    [InlineData("<p>As at 31 December 2024 the ratio held.</p>", "<p>As at 30 June 2025 the ratio held.</p>")]
    public void AFigureTheNewTextKeeps_OrABareNumberYearOrDate_IsNotReplaced(string oldText, string newText)
    {
        List<ReportTextPlace> report =
        [
            Paragraph(CHANGED, "Changed", oldText),
            Paragraph("p-other", "Other", "<p>The ratio was 18.4% in 2024, see note 12, as at 31 December 2024.</p>"),
        ];

        Assert.Empty(StaleFigures.Find(report, [new TextChange(CHANGED, oldText, newText)]));
    }

    [Fact]
    public void TheSentence_NamesOnePlaceWithItsFigure_OrUpToThreePlaces_AndGivesTheNextStep()
    {
        StaleFigure summary = new("p1", "Summary · Overview", false, "18.4%");
        StaleFigure table = new("t1", "the table in Capital adequacy · Key ratios", true, "18.4%");
        StaleFigure trend = new("p2", "Capital adequacy · Trend", false, "$412.6m");
        StaleFigure risk = new("p3", "Risk · Capital", false, "18.4%");

        Assert.Null(StaleFigures.Notice([], StaleFigureCause.Set));
        Assert.Equal(
            "Summary · Overview still states 18.4%, which these changes replace: check it, then edit it by hand or ask Inia to update it.",
            StaleFigures.Notice([summary], StaleFigureCause.Set));
        Assert.Equal(
            "Summary · Overview and Capital adequacy · Trend still state 18.4% or $412.6m, which this undo replaced: check them, and edit them by hand if they should change too.",
            StaleFigures.Notice([summary, trend], StaleFigureCause.Undo));
        Assert.Equal(
            "Summary · Overview and Risk · Capital still state 18.4%, which these changes replace: check them, then edit them by hand or ask Inia to update them.",
            StaleFigures.Notice([summary, risk], StaleFigureCause.Set));
        Assert.Equal(
            "Summary · Overview, the table in Capital adequacy · Key ratios, Capital adequacy · Trend and 1 more place still state 18.4% or $412.6m, which these changes replace: check them, then edit the paragraphs by hand or ask Inia to update them.",
            StaleFigures.Notice([summary, table, trend, risk], StaleFigureCause.Set));
    }

    [Fact]
    public void ATable_IsOnlyToBeChecked_SinceIniaCannotUpdateIt()
    {
        StaleFigure table = new("t1", "the table in Capital adequacy · Key ratios", true, "18.4%");
        StaleFigure other = new("t2", "the table in Risk · Limits", true, "18.4%");
        StaleFigure summary = new("p1", "Summary · Overview", false, "18.4%");

        Assert.Equal(
            "The table in Capital adequacy · Key ratios still states 18.4%, which these changes replace: check the table.",
            StaleFigures.Notice([table], StaleFigureCause.Set));
        Assert.Equal(
            "The table in Capital adequacy · Key ratios still states 18.4%, which this restore replaced: check the table.",
            StaleFigures.Notice([table], StaleFigureCause.Restore));
        Assert.Equal(
            "The table in Capital adequacy · Key ratios and the table in Risk · Limits still state 18.4%, which these changes replace: check the tables.",
            StaleFigures.Notice([table, other], StaleFigureCause.Set));
        Assert.Equal(
            "Summary · Overview and the table in Capital adequacy · Key ratios still state 18.4%, which this undo replaced: check them, and edit the paragraph by hand if it should change too.",
            StaleFigures.Notice([summary, table], StaleFigureCause.Undo));
    }

    [Fact]
    public void TwoPlacesOfTheSameName_AreNamedApart_ByTheirPositionUnderIt()
    {
        List<ReportTextPlace> report =
        [
            _changed,
            Paragraph("p-a", "Capital adequacy · Capital buffer", "<p>A ratio of 18.4% leaves a buffer.</p>"),
            Paragraph("p-b", "Capital adequacy · Capital buffer", "<p>The buffer rests on the 18.4% ratio.</p>"),
            Paragraph("p-c", "Capital adequacy · Capital buffer", "<p>No figure here.</p>"),
            new ReportTextPlace("t-a", "the table in Risk", true, ["18.4%"]),
            new ReportTextPlace("t-b", "the table in Risk", true, ["17.9%"]),
        ];

        List<StaleFigure> stale = StaleFigures.Find(report, [new TextChange(CHANGED, RATIO_OLD, RATIO_NEW)]);

        Assert.Equal(
            ["Capital adequacy · Capital buffer (paragraph 1)", "Capital adequacy · Capital buffer (paragraph 2)", "the table in Risk (table 1)"],
            stale.Select(static place => place.Place));
        Assert.Equal(
            "Capital adequacy · Capital buffer (paragraph 1), Capital adequacy · Capital buffer (paragraph 2) and the table in Risk (table 1) still state 18.4%, which these changes replace: check them, then edit the paragraphs by hand or ask Inia to update them.",
            StaleFigures.Notice(stale, StaleFigureCause.Set));
    }

    [Fact]
    public void ASmallCorrection_WithinTheMatchersRounding_StillReplacesTheFigure()
    {
        string oldText = "<p>Net capital was $412.6m.</p>";
        string newText = "<p>Net capital was $412.5m.</p>";
        List<ReportTextPlace> report =
        [
            Paragraph(CHANGED, "Changed", oldText),
            Paragraph("p-old", "Summary", "<p>Net capital of $412.6m covers the requirement.</p>"),
            Paragraph("p-new", "Outlook", "<p>Net capital of $412.5m covers the requirement.</p>"),
        ];

        List<StaleFigure> stale = StaleFigures.Find(report, [new TextChange(CHANGED, oldText, newText)]);

        Assert.Equal("p-old", Assert.Single(stale).ParagraphId);
        Assert.Equal("$412.6m", stale[0].Figure);
    }

    public static TheoryData<string, string, bool> TableCells => new()
    {
        { "18.4%", "18.4", true },
        { "18.4%", "18.40", false },
        { "5%", "5", false },
        { "12%", "12", false },
        { "2.0x", "2", false },
        { "2.0x", "2.0", true },
        { "$412m", "412", true },
        { "$412m", "412.0", false },
        { "18.4%", " 18.4 ", true },
        { "18.4%", "18", false },
        { "18.4%", "18.41", false },
        { "18.4%", "118.4", false },
        { "18.4%", "Ratio 18.4", false },
        { "$412.6m", "412.6", true },
        { "$412.6m", "$412.6m", true },
        { "$412.6m", "412,600", false },
        { "-18.4%", "(18.4)", true },
        { "-18.4%", "18.4", false },
        { "$1,204.5m", "1,204.5", true },
    };

    [Theory]
    [MemberData(nameof(TableCells))]
    public void ABareNumberInATableCell_StatesTheFigure_WhenItsNumberIsTheSame(string figure, string cell, bool found)
    {
        string oldText = $"<p>The figure was {figure}.</p>";
        List<StaleFigure> stale = StaleFigures.Find(
            [Paragraph(CHANGED, "Changed", oldText), new ReportTextPlace("t-ratios", "the table in Ratios", true, ["Capital ratio", cell])],
            [new TextChange(CHANGED, oldText, "<p>The figure was revised.</p>")]);

        Assert.Equal(found, stale.Any(static place => place.ParagraphId == "t-ratios"));
    }

    [Fact]
    public void ABareNumberInAParagraph_StillNeverStatesTheFigure()
    {
        List<StaleFigure> stale = StaleFigures.Find(
            [_changed, Paragraph("p-note", "Notes", "<p>18.4</p>")],
            [new TextChange(CHANGED, RATIO_OLD, RATIO_NEW)]);

        Assert.Empty(stale);
    }

    [Fact]
    public void PerCent_IsReadAsAPercentage_BothInTheChangeAndElsewhere()
    {
        string spelledOld = "<p>The capital ratio was 18.4 per cent at year end.</p>";
        string spelledNew = "<p>The capital ratio was 18.0 per cent at year end.</p>";
        List<ReportTextPlace> report =
        [
            Paragraph(CHANGED, "Changed", spelledOld),
            Paragraph("p-symbol", "Summary", "<p>A ratio of 18.4% leaves a buffer.</p>"),
            Paragraph("p-spelled", "Outlook", "<p>The ratio of 18.4 per cent is high.</p>"),
        ];

        Assert.Equal(["p-symbol", "p-spelled"], StaleFigures.Find(report, [new TextChange(CHANGED, spelledOld, spelledNew)]).Select(static place => place.ParagraphId));
        Assert.Equal(["p-spelled"], StaleFigures.Find([_changed, report[2]], [new TextChange(CHANGED, RATIO_OLD, RATIO_NEW)]).Select(static place => place.ParagraphId));
    }

    [Fact]
    public void TheMessageToInia_NumbersEachPlace_WithItsIdAndFigure()
    {
        string message = ReportFigureGate.Message(
        [
            new StaleFigure("p-summary", "Summary · Overview", false, "18.4%"),
            new StaleFigure("t-ratios", "the table in Capital adequacy · Key ratios", true, "18.4%"),
        ]);

        Assert.Contains("[F1] Paragraph p-summary (Summary · Overview) still states 18.4%.\n[F2] Table t-ratios (the table in Capital adequacy · Key ratios) still states 18.4%.", message.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("propose_paragraph_edit", message, StringComparison.Ordinal);
        Assert.DoesNotContain("{places}", message, StringComparison.Ordinal);
    }

    public static TheoryData<string, int[]> KeepAnswers => new()
    {
        { "KEEP F1", [1] },
        { "- KEEP F1", [1] },
        { "* **KEEP F2**", [2] },
        { "1. KEEP F1, F3.", [1, 3] },
        { "`KEEP F4`", [4] },
        { "__KEEP F1,F2__", [1, 2] },
        { "I would KEEP F1 as it is.", [] },
        { "KEEPING F1", [] },
    };

    [Theory]
    [MemberData(nameof(KeepAnswers))]
    public void AKeepLine_IsRead_WithAListMarkerBoldOrSeveralNumbers_AndLeftOutOfTheShownAnswer(string line, int[] numbers)
    {
        string answer = $"The ratio is now 18.0%.\n{line}\nThe buffer paragraph means something else.";

        Assert.Equal(numbers, ReportFigureGate.KeepNumbers(answer).Order());
        Assert.Equal(numbers.Length > 0, !ReportFigureGate.WithoutKeepLines(answer).Contains(line, StringComparison.Ordinal));
        Assert.Contains("The buffer paragraph means something else.", ReportFigureGate.WithoutKeepLines(answer), StringComparison.Ordinal);
    }

    private static ReportTextPlace Paragraph(string id, string place, string content)
    {
        return new ReportTextPlace(id, place, false, [StaleFigures.Text(content)]);
    }
}
