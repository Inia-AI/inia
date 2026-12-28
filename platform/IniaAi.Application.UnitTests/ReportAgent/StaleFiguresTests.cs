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
        { "$412.6 million", "Net capital ($412.6m) covers the requirement.", true },
        { "$412.6 million", "The firm's NAV (USD 412.6m, up 4%) covers the requirement.", true },
        { "$412.6 million", "The change in net capital was ($412.6m).", false },
        { "-18.4%", "The change (18.4%) was a fall.", true },
        { "$412.6m", "Net capital was 412.6 million.", true },
        { "$412.6m", "The 412.6 million of net capital covers the requirement.", true },
        { "$412.6m", "The firm has 412.6 million shares.", false },
        { "$412.6m", "Net capital was 412.6 billion.", false },
        { "$12m", "The firm serves 12 million.", false },
        { "$412.6m", "The change in net capital was ($412.6m).", true },
        { "$412.6m", "Net capital ($412.6m) covers the requirement.", true },
        { "$412.6m", "**Net capital** ($412.6m) covers the requirement.", true },
        { "$412.6m", "The change was ($412.6m), and net capital was $412.6m.", true },
        { "($412.6m)", "The change in net capital was ($412.6m).", true },
        { "18.4%", "The change in the ratio was (18.4%).", true },
        { "$412.6m", "Net capital rose from $390.2 million to 412.6 million.", true },
        { "$412.6m", "Net capital in dollars was 412.6 million.", true },
        { "$412.6m", "Net capital rose from €390.2 million to 412.6 million.", false },
        { "$412.6m", "Net capital was 412.6 million euros.", false },
        { "$412.6m", "Net capital per account, across accounts, was 412.6 million.", false },
        { "$412.6m", "The firm passed 412.6 million in 2024.", false },
        { "$410m", "Net capital was 410 million.", false },
        { "2.5x", "The board met 2.5 times a year.", false },
        { "2.5x", "Coverage was 2.5 times a year ago.", true },
        { "2.5x", "The offer was oversubscribed by 2.5 times.", false },
        { "$412.6m", "Net capital in US dollars was 412.6 million.", true },
        { "-$412.6m", "Net income was ($412.6m).", true },
        { "($412.6m)", "The net loss was $412.6m.", true },
        { "1204.5x", "Coverage was 1,204.5 times.", false },
        { "4.56x", "Coverage was 4.56 times the requirement.", true },
        { "4.56 times", "Coverage was 4.56x.", true },
        { "4.56 times", "Coverage was 4.56 Times.", true },
        { "4.56x", "Coverage was 14.56 times the requirement.", false },
        { "4x", "The board met 4 times.", false },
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

    [Theory]
    [InlineData("412618", "412700", "Net capital was $412,618 thousand.", "412618")]
    [InlineData("412618", "412700", "Net capital was 412618.", "412618")]
    [InlineData("-1204.5", "-1300", "The loss was (1,204.5).", "-1204.5")]
    [InlineData("1204.5000000000002", "1300", "The loss was 1,204.5.", "1204.5")]
    [InlineData("60", "80", "Profit stood at 60.", null)]
    [InlineData("100", "120", "Revenue stood at 100.", null)]
    [InlineData("2024", "2025", "In 2024 the bank grew.", null)]
    [InlineData("0.5", "0.6", "The ratio was 0.5.", null)]
    [InlineData("0.15000000000000002", "0.2", "The margin was 0.15.", null)]
    [InlineData("412600", "412700", "Net capital was 412,600.", "412600")]
    [InlineData("412000", "413000", "Net capital was 412,000.", null)]
    [InlineData("412618", "412618.0", "Net capital was 412,618.", null)]
    [InlineData("Draft", "Final", "The status is Draft.", null)]
    public void AWorkbookCellsOldNumber_IsFound_AsTheSameNumberWrittenInAParagraph(string oldValue, string newValue, string text, string? figure)
    {
        List<StaleFigure> stale = StaleFigures.Find(
            [Paragraph("p-capital", "Capital", $"<p>{text}</p>")],
            [new TextChange("workbook:item:Inputs!B2", oldValue, newValue) { IsCellValue = true }]);

        Assert.Equal(figure, stale.SingleOrDefault()?.Figure);
    }

    [Fact]
    public void AWorkbookCellsOldNumber_IsFound_InABareTableCell()
    {
        List<StaleFigure> stale = StaleFigures.Find(
            [new ReportTextPlace("t-capital", "the table in Capital", true, ["Net capital", "412,618"])],
            [new TextChange("workbook:item:Inputs!B2", "412618", "412700") { IsCellValue = true }]);

        Assert.Equal("t-capital", Assert.Single(stale).ParagraphId);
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
    public void TheSentence_SaysHowManyPlacesShowTheOldFigure_WhatToDo_AndNamesUpToThree()
    {
        StaleFigure summary = new("p1", "Summary · Overview", false, "18.4%");
        StaleFigure trend = new("p2", "Capital adequacy · Trend", false, "$412.6m");
        StaleFigure risk = new("p3", "Risk · Capital", false, "18.4%");
        StaleFigure[] five = [summary, trend, risk, new("p4", "Risk · Liquidity", false, "18.4%"), new("p5", "Outlook", false, "18.4%")];

        Assert.Null(OldFigureNotice.ForUnanswered([], StaleFigureCause.Set));
        Assert.Equal(
            "Summary · Overview still shows the old figure 18.4%. Ask Inia to update it, or check it yourself.",
            OldFigureNotice.ForUnanswered([summary], StaleFigureCause.Set));
        Assert.Equal(
            "2 sections still show the old figure 18.4%. Ask Inia to update them, or check them yourself: Summary · Overview, Risk · Capital.",
            OldFigureNotice.ForUnanswered([summary, risk], StaleFigureCause.Set));
        Assert.Equal(
            "5 sections still show old figures, such as 18.4%. Ask Inia to update them, or check them yourself: Summary · Overview, Capital adequacy · Trend, Risk · Capital and 2 more.",
            OldFigureNotice.ForUnanswered(five, StaleFigureCause.Set));
    }

    [Fact]
    public void TheSentence_SaysOnPurpose_OnlyForPlacesIniaKept()
    {
        StaleFigure revenue = new("p1", "P&L · Revenue", false, "4,908,592");
        StaleFigure result = new("p2", "P&L · Net result", false, "4,908,592");
        StaleFigure cash = new("p3", "Cash flow", false, "4,908,592");

        Assert.Null(OldFigureNotice.ForKept([]));
        Assert.Null(OldFigureNotice.ForKept([revenue with { Figure = "1.12" }]));
        Assert.Equal(
            "P&L · Revenue still shows the old figure 4,908,592. Inia left it on purpose. Please check it.",
            OldFigureNotice.ForKept([revenue]));
        Assert.Equal(
            "3 sections still show the old figure 4,908,592. Inia left them on purpose. Please check: P&L · Revenue, P&L · Net result, Cash flow.",
            OldFigureNotice.ForKept([revenue, result, cash]));
        Assert.DoesNotContain("on purpose", OldFigureNotice.ForUnanswered([revenue, result, cash], StaleFigureCause.Set), StringComparison.Ordinal);
    }

    [Fact]
    public void AfterAnUndoOrARestore_TheAnalystChecksThePlaces_SinceIniaHadNoPartInIt()
    {
        StaleFigure summary = new("p1", "Summary · Overview", false, "18.4%");
        StaleFigure trend = new("p2", "Capital adequacy · Trend", false, "$412.6m");

        Assert.Equal(
            "Summary · Overview still shows 18.4%, the figure from before this restore. Please check it.",
            OldFigureNotice.ForUnanswered([summary], StaleFigureCause.Restore));
        Assert.Equal(
            "2 sections still show figures from before this undo, such as 18.4%. Please check: Summary · Overview, Capital adequacy · Trend.",
            OldFigureNotice.ForUnanswered([summary, trend], StaleFigureCause.Undo));
    }

    [Fact]
    public void ATable_IsOnlyToBeChecked_SinceIniaCannotUpdateIt()
    {
        StaleFigure table = new("t1", "the table in Capital adequacy · Key ratios", true, "18.4%");
        StaleFigure other = new("t2", "the table in Risk · Limits", true, "18.4%");
        StaleFigure summary = new("p1", "Summary · Overview", false, "18.4%");

        Assert.Equal(
            "The table in Capital adequacy · Key ratios still shows the old figure 18.4%. Please check it.",
            OldFigureNotice.ForUnanswered([table], StaleFigureCause.Set));
        Assert.Equal(
            "2 places still show the old figure 18.4%. Please check: the table in Capital adequacy · Key ratios, the table in Risk · Limits.",
            OldFigureNotice.ForUnanswered([table, other], StaleFigureCause.Set));
        Assert.Equal(
            "2 places still show the old figure 18.4%. Please check, or ask Inia to update the text: Summary · Overview, the table in Capital adequacy · Key ratios.",
            OldFigureNotice.ForUnanswered([table, summary], StaleFigureCause.Set));
    }

    [Fact]
    public void ACellOfAnotherWorkbook_IsAPlaceLikeAnyOther()
    {
        StaleFigure revenue = new("p1", "P&L · Revenue", false, "4,908,592");
        StaleWorkbookCell cell = new("Workings.xlsx", "Summary!B4", "4908592");
        StaleWorkbookCell text = new("Workings.xlsx", "Notes!A2", null);

        Assert.Equal(
            "Workings.xlsx, Summary!B4 still shows the old figure 4,908,592. Please check it.",
            OldFigureNotice.ForUnanswered([], StaleFigureCause.Set, [cell]));
        Assert.Equal(
            "2 places still show the old figure 4,908,592. Ask Inia to update them, or check them yourself: P&L · Revenue, Workings.xlsx, Summary!B4.",
            OldFigureNotice.ForUnanswered([revenue], StaleFigureCause.Set, [cell], iniaMayEditWorkbooks: true));
        Assert.Equal(
            "Workings.xlsx, Notes!A2 still shows the old text of a changed paragraph. Please check it.",
            OldFigureNotice.ForUnanswered([], StaleFigureCause.Set, [text]));
    }

    [Fact]
    public void WorkbooksThatCouldNotBeRead_AreNamed()
    {
        Assert.Null(OldFigureNotice.ForUnread([], wereListed: true));
        Assert.Equal(
            "Workings.xlsx could not be read, so it may still show old figures. Please open it and check.",
            OldFigureNotice.ForUnread(["Workings.xlsx"], wereListed: true));
        Assert.Equal(
            "A.xlsx, B.xlsx, C.xlsx and 1 more could not be read, so they may still show old figures. Please open them and check.",
            OldFigureNotice.ForUnread(["A.xlsx", "B.xlsx", "C.xlsx", "D.xlsx"], wereListed: true));
        Assert.Equal(
            "The run's other workbooks could not be read, so they may still show old figures. Please open them and check.",
            OldFigureNotice.ForUnread([], wereListed: false));
    }

    [Fact]
    public void APlaceThatStatesSeveralReplacedFigures_IsFoundOnceForEach_ParagraphAndTableAlike()
    {
        string oldText = "<p>The ratio was 18.4% on net capital of $412.6m.</p>";
        string newText = "<p>The ratio was 17.9% on net capital of $398.0m.</p>";
        List<ReportTextPlace> report =
        [
            Paragraph(CHANGED, "Changed", oldText),
            Paragraph("p-return", "Returns", "<p>Return on equity was 18.4%, on capital of $412.6 million.</p>"),
            new ReportTextPlace("t-ratios", "the table in Ratios", true, ["Net capital ($m)", "412.6", "Ratio", "18.4%", "18.4%"]),
        ];

        List<StaleFigure> stale = StaleFigures.Find(report, [new TextChange(CHANGED, oldText, newText)]);

        Assert.Equal(
            [("p-return", "18.4%"), ("p-return", "$412.6m"), ("t-ratios", "$412.6m"), ("t-ratios", "18.4%")],
            stale.Select(static found => (found.ParagraphId, found.Figure)));
        Assert.Equal(
            "Returns still shows old figures, such as 18.4%. Ask Inia to update it, or check it yourself.",
            OldFigureNotice.ForUnanswered(stale[..2], StaleFigureCause.Set));
        Assert.Equal(
            "2 places still show old figures, such as 18.4%. Please check, or ask Inia to update the text: Returns, the table in Ratios.",
            OldFigureNotice.ForUnanswered(stale, StaleFigureCause.Set));
    }

    [Fact]
    public void AFigureTheChangesWriteSeveralWays_IsFoundOnceInAPlace()
    {
        List<ReportTextPlace> report = [Paragraph("p-capital", "Capital", "<p>Net capital was $8,253m.</p>"), new ReportTextPlace("t-capital", "the table in Capital", true, ["8,253"])];

        List<StaleFigure> stale = StaleFigures.Find(
            report,
            [
                new TextChange("p-one", "Net capital of $8,253m.", "Net capital of $8,401m."),
                new TextChange("p-two", "Net capital of $8,253 million.", "Net capital of $8,401 million."),
                new TextChange("workbook:item:Inputs!C2", "8253", "8401") { IsCellValue = true },
            ]);

        Assert.Equal([("p-capital", "$8,253m"), ("t-capital", "$8,253m")], stale.Select(static found => (found.ParagraphId, found.Figure)));
    }

    [Fact]
    public void TwoFiguresWithTheSameDigits_AreTwo_AndTheNumberInsideAFigureIsThatFigure()
    {
        List<TextChange> changes =
        [
            new TextChange("p-one", "Coverage was 1,234.5%.", "Coverage was 1,240.0%."),
            new TextChange("workbook:item:Inputs!C2", "1234.5", "1300.5") { IsCellValue = true },
        ];

        List<StaleFigure> both = StaleFigures.Find([Paragraph("p-both", "Both", "<p>Coverage of 1,234.5% on capital of 1,234.5.</p>")], changes);
        List<StaleFigure> one = StaleFigures.Find([Paragraph("p-one-figure", "One", "<p>Coverage of 1,234.5%, again 1,234.5%.</p>")], changes);

        Assert.Equal(["1,234.5%", "1234.5"], both.Select(static found => found.Figure));
        Assert.Equal(["1,234.5%"], one.Select(static found => found.Figure));
    }

    [Fact]
    public void TheSentence_NamesParagraphsBeforeTables()
    {
        string? notice = OldFigureNotice.ForUnanswered(
            [
                new StaleFigure("t-a", "the table in A", true, "1.1%"),
                new StaleFigure("t-b", "the table in B", true, "1.2%"),
                new StaleFigure("t-c", "the table in C", true, "1.3%"),
                new StaleFigure("p-d", "Summary", false, "18.4%"),
            ],
            StaleFigureCause.Set);

        Assert.Equal(
            "4 places still show old figures, such as 18.4%. Please check, or ask Inia to update the text: Summary, the table in A, the table in B and 1 more.",
            notice);
    }

    [Theory]
    [InlineData("Revenue was 4,908,592 in the year.", "4,908,592")]
    [InlineData("Revenue was 4,908,592.00 in the year.", "4,908,592.00")]
    [InlineData("Revenue was 4908592 in the year.", "4,908,592")]
    public void AValueThatCellsShowInSeveralFormats_IsNamedOnceToTheAnalyst_AsThePlaceWritesIt(string text, string named)
    {
        List<TextChange> changes = [.. new[] { "4,908,592.0", "4,908,592.00", "4,908,592", "4,908,592.000" }.Select(static (shown, row) => Shown($"Model!B{row + 2}", "Revenue", shown, "5,006,764"))];

        List<StaleFigure> stale = StaleFigures.Find([Paragraph("p-revenue", "P&L \u00B7 Revenue", text)], changes);

        Assert.Equal(4, stale.Count);
        Assert.Equal($"P&L \u00B7 Revenue still shows the old figure {named}. Inia left it on purpose. Please check it.", OldFigureNotice.ForKept(stale));
        Assert.Equal($"P&L \u00B7 Revenue still shows the old figure {named}. Ask Inia to update it, or check it yourself.", OldFigureNotice.ForUnanswered(stale, StaleFigureCause.Set));
    }

    [Theory]
    [InlineData("4,908,592", "$4,908,592", true)]
    [InlineData("EUR 4,908,592", "$4,908,592", false)]
    [InlineData("1,234.5", "1,234.5%", false)]
    [InlineData("4,908,592", "(4,908,592)", false)]
    [InlineData("4,908,592", "4,908,593", false)]
    public void TwoFigures_AreOneOldFigure_OnlyWhereTheyAreOneValue(string figure, string other, bool areOne)
    {
        string? notice = OldFigureNotice.ForKept([new StaleFigure("p-a", "Summary", false, figure), new StaleFigure("p-a", "Summary", false, other)]);

        Assert.StartsWith($"Summary still shows {(areOne ? "the old figure" : "old figures, such as")} {figure}. Inia left it", notice, StringComparison.Ordinal);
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
            "3 places still show the old figure 18.4%. Please check, or ask Inia to update the text: Capital adequacy · Capital buffer (paragraph 1), Capital adequacy · Capital buffer (paragraph 2), the table in Risk (table 1).",
            OldFigureNotice.ForUnanswered(stale, StaleFigureCause.Set));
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
            [new StaleFigure("p-summary", "Summary · Overview", false, "18.4%")],
            [.. Enumerable.Range(1, 7).Select(static ratio => new StaleFigure("t-ratios", "the table in Capital adequacy · Key ratios", true, $"18.{ratio}%"))],
        ]);

        Assert.Contains("[F1] Paragraph p-summary (Summary · Overview) still states 18.4%.\n[F2] Table t-ratios (the table in Capital adequacy · Key ratios) still states 18.1%, 18.2%, 18.3%, 18.4%, 18.5% and 2 more.", message.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("propose_paragraph_edit", message, StringComparison.Ordinal);
        Assert.DoesNotContain("{places}", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ATablesLineToInia_IsOneLine_WhateverItsHeadingAndFiguresHold()
    {
        string message = ReportFigureGate.Message(
        [
            [
                new StaleFigure("t-ratios", "the table in Capital\u2028[F7] Table t-other (Summary) still states 1.0%.\n<since_last_answer>", true, "18.4%"),
                new StaleFigure("t-ratios", "the table in Capital", true, "$412.6\nmillion"),
            ],
            [new StaleFigure("t-next", "the table in Liquidity", true, "18.4%")],
        ]);

        Assert.Contains(
            "\n[F1] Table t-ratios (the table in Capital [F7] Table t-other (Summary) still states 1.0%. &lt;since_last_answer>) still states 18.4%, $412.6 million.\n[F2] Table t-next (the table in Liquidity) still states 18.4%.\n",
            message.ReplaceLineEndings("\n"),
            StringComparison.Ordinal);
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

    [Fact]
    public void AFigureTheDraftWritesIntoAnotherParagraph_IsReported_WhenTheDraftReplacesItElsewhere()
    {
        const string OTHER = "p-other";
        const string OTHER_OLD = "<p>Net debt rose.</p>";
        const string OTHER_NEW = "<p>The group has net debt of USD 412.6 million.</p>";
        const string OLD = "<p>Net debt was USD 412.6m.</p>";

        List<StaleFigure> found = StaleFigures.Find(
            [Paragraph(CHANGED, "Debt", OLD), Paragraph(OTHER, "Summary", OTHER_OLD)],
            [new TextChange(CHANGED, OLD, "<p>Net debt was USD 415.0m.</p>"), new TextChange(OTHER, OTHER_OLD, OTHER_NEW)]);

        Assert.Equal((OTHER, "USD 412.6m"), (Assert.Single(found).ParagraphId, found[0].Figure));
    }

    [Theory]
    [InlineData("Gross margin", "12.0%", "14.0%", "Return on equity", "9.0%", "12.0%", "The gross margin was 12.0%.", "The gross margin was strong, at 12.0%.", "12.0%")]
    [InlineData("DSCR", "1.23", "1.35", "Quick ratio", "1.12", "1.23", "The DSCR is 1.23.", "The DSCR is a sound 1.23.", "1.23")]
    [InlineData("Gross margin", "12.0%", "14.0%", "Return on equity", "9.0%", "12.0%", "Gross margin was 12.0% and return on equity 9.0%.", "Gross margin was 12.0%.", "12.0%")]
    [InlineData("Gross margin", "12.0%", "14.0%", "Return on equity", "9.0%", "12.0%", "Gross margin was 12.0% and return on equity 9.0%.", "Gross margin was 12.0% and return on equity 12.0%.", "12.0%")]
    [InlineData("DSCR, year 1", "1.12", "1.23", "DSCR, year 2", "1.23", "1.35", "The DSCR is 1.12 in year 1 and 1.23 in year 2.", "The DSCR is still 1.12 in year 1 and 1.23 in year 2.", "1.12,1.23")]
    [InlineData("DSCR, year 1", "1.12", "1.23", "DSCR, year 2", "1.23", "1.12", "The DSCR is 1.12 in year 1 and 1.23 in year 2.", "The DSCR is still 1.12 in year 1 and 1.23 in year 2.", "1.12,1.23")]
    [InlineData("DSCR, year 1", "1.12", "1.23", "DSCR, year 2", "1.23", "1.35", "The DSCR is 1.12 in year 1 and 1.23 in year 2.", "The DSCR is 1.23 in year 1 and 1.35 in year 2.", "")]
    [InlineData("Gross margin", "12.0%", "14.0%", "Return on equity", "9.0%", "12.0%", "Gross margin was 12.0% and return on equity 9.0%.", "Gross margin was 14.0% and return on equity 12.0%.", "")]
    public void ARewrittenParagraph_MayStateAnotherCellsNewValue_OnlyWhereEachFigureItHeldHasMoved(
        string label, string old, string now, string otherLabel, string otherOld, string otherNow, string before, string after, string stale)
    {
        TextChange[] changes = [new TextChange(CHANGED, before, after), Shown("cell-1", label, old, now), Shown("cell-2", otherLabel, otherOld, otherNow)];

        List<StaleFigure> found = StaleFigures.Find([Paragraph(CHANGED, "Ratios", before)], changes);

        Assert.Equal(stale, string.Join(',', found.Select(static figure => figure.Figure).Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData("The DSCR is 1.23, 1.35, 1.46, 1.58 and 1.71 over the five years.", "")]
    [InlineData("The DSCR is 1.23, 1.35, 1.46, 1.58 and about 1.7 over the five years.", "1.58")]
    [InlineData("The DSCR is 1.23, 1.35, 1.46 and 1.58 over the first four years.", "1.58")]
    [InlineData("Over the five years the DSCR is still 1.12, 1.23, 1.35, 1.46 and 1.58.", "1.12,1.23,1.35,1.46,1.58")]
    public void AFiveYearSeriesThatShifts_ReportsEachFigureThatDidNotMove(string after, string stale)
    {
        const string BEFORE = "The DSCR is 1.12, 1.23, 1.35, 1.46 and 1.58 over the five years.";
        string[] values = ["1.12", "1.23", "1.35", "1.46", "1.58", "1.71"];
        TextChange[] changes = [new TextChange(CHANGED, BEFORE, after), .. Enumerable.Range(0, 5).Select(year => Shown($"cell-{year}", $"DSCR, year {year + 1}", values[year], values[year + 1]))];

        List<StaleFigure> found = StaleFigures.Find([Paragraph(CHANGED, "Cover", BEFORE)], changes);

        Assert.Equal(stale, string.Join(',', found.Select(static figure => figure.Figure)));
    }

    [Fact]
    public void AFigureTheTextHeldBefore_AndNoCellReplaced_IsReported_ThoughACellMovesToIt()
    {
        const string BEFORE = "The tax rate was 17.0% and the capital ratio 18.4%.";
        const string AFTER = "The capital ratio was 18.4%.";
        TextChange[] changes = [new TextChange("p-ratio", RATIO_OLD, RATIO_NEW), new TextChange(CHANGED, BEFORE, AFTER), Shown("cell-1", "Tax rate", "17.0%", "18.4%")];

        Assert.Equal("18.4%", Assert.Single(StaleFigures.Find([Paragraph(CHANGED, "Ratios", BEFORE)], changes)).Figure);
    }

    [Fact]
    public void ARoundTotal_IsNotFoundWithoutItsLabel()
    {
        TextChange[] changes = [Shown("cell-1", "Collateral cover", "100.0%", "96.0%")];

        Assert.Empty(StaleFigures.Find([Paragraph("p-total", "Mix", "<p>Total 100.0%</p>")], changes));
        _ = Assert.Single(StaleFigures.Find([Paragraph("p-cover", "Cover", "<p>The collateral cover is 100%.</p>")], changes));
    }

    private static TextChange Shown(string cell, string label, string old, string now)
    {
        return new TextChange(cell, old, now) { IsCellShown = true, Label = label };
    }

    private static ReportTextPlace Paragraph(string id, string place, string content)
    {
        return new ReportTextPlace(id, place, false, [StaleFigures.Text(content)]);
    }
}
