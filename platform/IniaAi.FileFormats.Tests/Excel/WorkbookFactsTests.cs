using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using IniaAi.FileFormats.Excel.CellCheck;

namespace IniaAi.FileFormats.Tests.Excel;

/// <summary>
/// What the report gate reads from a workbook besides its changes: a value as its cell shows it,
/// the cells a template marks as outcomes by a defined name, the cells that store text and those
/// that store a typed number, and what the sheet calls the row and the column of a cell.
/// </summary>
public class WorkbookFactsTests
{
    private const string WORKBOOK = "xl/workbook.xml";
    private const string INPUTS = "xl/worksheets/sheet1.xml";
    private const string STYLES = "xl/styles.xml";
    private const string PERCENT = "2";
    private const string DATE = "3";
    private const string FORMULA = "=";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0.18394, "0.0%", "18.4%")]
    [InlineData(0.18394, "10", "18.39%")]
    [InlineData(8253, "#,##0", "8,253")]
    [InlineData(8253, "3", "8,253")]
    [InlineData(1.5, "General", "1.5")]
    [InlineData(1.5, "", "1.5")]
    public void AValue_IsShownAsItsCellShowsIt(double value, string format, string shown)
    {
        Assert.Equal(shown, WorkbookFacts.Shown(value, format, isDate1904: false));
    }

    [Fact]
    public void AnOutcomeName_ThatRefersToOneCell_MarksItByItsLabel_AndARangeOrAnotherWorkbookIsLeftOut()
    {
        byte[] workbook = Rewrite(Original(), WORKBOOK, xml => xml.Replace(
            "<definedNames>",
            "<definedNames><definedName name=\"INIA_OUTCOME_Tier_2_cap\">Inputs!$B$3</definedName>"
            + "<definedName name=\"INIA_OUTCOME_Range\">Inputs!$B$2:$B$3</definedName>"
            + "<definedName name=\"INIA_OUTCOME_Linked\">[1]Sheet1!$A$1</definedName>",
            StringComparison.Ordinal));

        WorkbookFacts facts = WorkbookFacts.Read(workbook)!;

        Assert.Equal([new WorkbookOutcomeCell("Tier 2 cap", "Inputs!B3")], facts.OutcomeCells);
        Assert.Equal(2, facts.DroppedOutcomeNames);
        Assert.False(facts.IsDate1904);
    }

    [Fact]
    public void TwoOutcomeCellsOfOneLabel_AreToldApartByTheirSheets()
    {
        byte[] workbook = Rewrite(Original(), WORKBOOK, xml => xml.Replace(
            "<definedNames>",
            "<definedNames><definedName name=\"INIA_OUTCOME_Rating\" localSheetId=\"0\">Inputs!$B$2</definedName>"
            + "<definedName name=\"INIA_OUTCOME_Rating\" localSheetId=\"1\">Summary!$B$1</definedName>",
            StringComparison.Ordinal));

        WorkbookFacts facts = WorkbookFacts.Read(workbook)!;

        Assert.Equal([new WorkbookOutcomeCell("Rating (Inputs)", "Inputs!B2"), new WorkbookOutcomeCell("Rating (Summary)", "Summary!B1")], facts.OutcomeCells);
    }

    [Fact]
    public void AStoredValue_IsShownInItsCellsNumberFormat_AndTextStaysAsItIs()
    {
        WorkbookFacts facts = WorkbookFacts.Read(Original())!;

        Assert.Equal("3", facts.FormatOf("Inputs!B2"));
        Assert.Equal("4,127", facts.ShownIn("Inputs!B2", "4126.5"));
        Assert.Equal("Draft", facts.ShownIn("Inputs!B4", "Draft"));
        Assert.Null(facts.ShownIn("Inputs!B2", null));
        Assert.Equal("Sheet name!A1", WorkbookFacts.RuntimeName("'Sheet name'!$A$1"));
    }

    [Fact]
    public void TextCells_AreSharedAndInlineStrings_NamedAsTheCellCheckNamesThem_UpToTheLimit()
    {
        byte[] workbook = Rewrite(Original(), INPUTS, sheet => sheet.Replace(
            "</sheetData>",
            "<row r=\"6\"><c r=\"A6\" t=\"inlineStr\"><is><t>Revenue rose to 8,253.</t></is></c></row></sheetData>",
            StringComparison.Ordinal));

        WorkbookFacts facts = WorkbookFacts.Read(workbook)!;
        IReadOnlyList<WorkbookTextCell> cells = facts.TextCells(max: 1000);

        Assert.Contains(new WorkbookTextCell("Inputs!A2", "Revenue"), cells);
        Assert.Contains(new WorkbookTextCell("Inputs!A6", "Revenue rose to 8,253."), cells);
        Assert.DoesNotContain(cells, static cell => cell.Cell == "Inputs!B2");
        Assert.Equal(2, facts.TextCells(max: 2).Count);
    }

    [Fact]
    public void TypedNumbers_LeaveOutFormulasAndText_AndStopAtTheLimit()
    {
        byte[] workbook = Rewrite(Original(), INPUTS, sheet => sheet.Replace(
            "</sheetData>",
            "<row r=\"6\"><c r=\"A6\"><v>4908592</v></c><c r=\"B6\" t=\"n\"><v>733546.5</v></c><c r=\"C6\"><f>A6*2</f><v>9817184</v></c><c r=\"D6\" t=\"str\"><v>4908592</v></c></row></sheetData>",
            StringComparison.Ordinal));

        WorkbookFacts facts = WorkbookFacts.Read(workbook)!;
        string[] wanted = ["4908592", "733546.5", "9817184"];

        Assert.Equal([new WorkbookNumberCell("Inputs!A6", "4908592"), new WorkbookNumberCell("Inputs!B6", "733546.5")], facts.TypedNumbers(wanted.Contains, max: 10));
        _ = Assert.Single(facts.TypedNumbers(wanted.Contains, max: 1));
    }

    [Theory]
    [InlineData("14", true)]
    [InlineData("dd/mm/yyyy", true)]
    [InlineData("mmm-yy", true)]
    [InlineData("#,##0", false)]
    [InlineData("0.0%", false)]
    [InlineData("0", false)]
    [InlineData("General", false)]
    [InlineData("", false)]
    public void AFormat_IsADate_WhenItShowsOne(string format, bool isDate)
    {
        Assert.Equal(isDate, WorkbookFacts.IsDate(format));
    }

    [Fact]
    public void ARowLabel_IsTheLeftmostTextBeforeTheCellInItsRow_AndACellWithNoneHasNone()
    {
        byte[] workbook = Rewrite(Original(), INPUTS, sheet => sheet.Replace(
            "</sheetData>",
            "<row r=\"6\"><c r=\"B6\" t=\"inlineStr\"><is><t>Net debt</t></is></c><c r=\"C6\" t=\"inlineStr\"><is><t>USD m</t></is></c><c r=\"D6\"><v>12</v></c></row>"
            + "<row r=\"7\"><c r=\"A7\"><v>3</v></c><c r=\"B7\"><v>4</v></c></row></sheetData>",
            StringComparison.Ordinal));

        IReadOnlyDictionary<string, string> labels = WorkbookFacts.Read(workbook)!.RowLabels(["Inputs!B2", "Inputs!C3", "Inputs!D6", "Inputs!B6", "Inputs!B7", "Inputs!A2", "Summary!B1", "Missing!A1", "not a cell"]);

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["Inputs!B2"] = "Revenue",
                ["Inputs!C3"] = "Costs",
                ["Inputs!D6"] = "Net debt",
                ["Summary!B1"] = "Profit",
            },
            labels);
    }

    [Theory]
    [InlineData("Sheet name!A1", "'Sheet name'!A1")]
    [InlineData("'Sheet name'!A1", "'Sheet name'!A1")]
    [InlineData("Inputs!$B$2", "Inputs!B2")]
    [InlineData("not a cell", null)]
    public void ACellName_FromTheRuntimeOrExcel_IsNamedAsTheCellCheckNamesIt(string cell, string? name)
    {
        Assert.Equal(name, WorkbookFacts.CellName(cell));
    }

    [Fact]
    public void BytesThatAreNotAWorkbook_GiveNoFacts()
    {
        Assert.Null(WorkbookFacts.Read("not a workbook"u8.ToArray()));
    }

    [Fact]
    public void ARowLabel_IsTheReadableTextAfterAnInternalKey_AndTheKeyWhenThereIsNone()
    {
        WorkbookFacts facts = Sheet(
            ["is_gross_profit", "USD", "Gross profit", 100, 110],
            ["usd_is_net_income", 100, 110],
            ["is_tax", "USD", 100, "Checked", 110],
            ["EBITDA", "USD m", 100, 110]);

        IReadOnlyDictionary<string, string> labels = facts.RowLabels(["Inputs!E1", "Inputs!C2", "Inputs!E3", "Inputs!D4"]);

        Assert.Equal(["Gross profit", "usd_is_net_income", "is_tax", "EBITDA"], new[] { "Inputs!E1", "Inputs!C2", "Inputs!E3", "Inputs!D4" }.Select(cell => labels[cell]));
    }

    [Fact]
    public void AColumnHeading_IsThePeriodOverTheTable_WrittenAsTheSheetShowsIt()
    {
        WorkbookFacts facts = Sheet(
            ["Forecast"],
            ["USD m", "FY24", 2025, (46022, DATE), "FY27E"],
            ["Revenue", 100, 110, 120, 130],
            ["Growth", (0.1, PERCENT), (0.1, PERCENT), (0.1, PERCENT), (0.1, PERCENT)],
            ["Rating", "BBB", "BBB+", "A-", "A"],
            ["Margin", (0.2, PERCENT), (0.2, PERCENT), (0.2, PERCENT), (0.2, PERCENT)]);

        Assert.Equal(["FY24", "2025", "12/31/2025", "FY27E"], Headings(facts, "B3", "C4", "D3", "E6"));
    }

    [Fact]
    public void AColumnHeading_OfACountedPeriod_CarriesTheRowsOwnWord()
    {
        WorkbookFacts facts = Sheet(
            ["Month", 1, 2, 3, 2026, 4],
            ["Sales", 10, 11, 12, 33, 13]);

        WorkbookFacts titled = Sheet(["Ratios", 1, 2, 3], ["Sales", 10, 11, 12]);

        Assert.Equal(["Month 1", "Month 3", "2026", "Month 4"], Headings(facts, "B2", "D2", "E2", "F2"));
        Assert.Equal(["1", "3"], Headings(titled, "B2", "D2"));
    }

    [Fact]
    public void AColumnHeading_OfASignAlone_NamesTheColumnItBelongsTo()
    {
        WorkbookFacts facts = Sheet(
            ["", 2024, "%", 2025, "%"],
            ["Sales", 10, (1, PERCENT), 11, (1, PERCENT)]);

        Assert.Equal(["2024 %", "2025", "2025 %"], Headings(facts, "C2", "D2", "E2"));
    }

    [Fact]
    public void AColumnHeading_IsTheNearestTablesOwn_AndALineOfValuesIsNeverOne()
    {
        WorkbookFacts facts = Sheet(
            ["Case", "Low", "Base", "High"],
            ["Sales", 10, 20, 30],
            ["Check", "OK", "OK", "OK"],
            ["Costs", 5, 6, 7],
            ["Lender", "North bank", "South bank", "West bank"],
            ["Margin", 1, 2, 3]);

        Assert.Equal(["Base", "Base", "Base"], Headings(facts, "C2", "C4", "C6"));
    }

    [Fact]
    public void AColumn_WhoseHeadingTheSheetLeavesUnclear_HasNone()
    {
        WorkbookFacts facts = Sheet(
            ["", "FY24", "FY25"],
            ["Sales", 10, 20],
            [""],
            ["Rating", "BBB", "A"],
            ["Score", 61, 72]);
        WorkbookFacts loneText = Sheet(["Notes"], [42]);
        WorkbookFacts settings = Sheet(["", "FY24", "FY25", "FY26"], ["Sales", 10, 20, 30], ["Loan term", 60]);

        Assert.Empty(facts.ColumnHeadings(["Inputs!B5", "Inputs!C5", "Inputs!A2", "Missing!A1", "not a cell"]));
        Assert.Empty(loneText.ColumnHeadings(["Inputs!A2"]));
        Assert.Empty(settings.ColumnHeadings(["Inputs!B3"]));
        Assert.Equal(["FY25"], Headings(facts, "C2"));
    }

    [Fact]
    public void TheCellsBeforeANewColumn_AreTheFilledOnesOfItsRow_AfterTheLabel_AsTheyShow()
    {
        WorkbookFacts facts = Sheet(
            ["", "FY23", "FY24", "FY25", "FY26", "FY27E"],
            ["Sales", 1000, 1100, 1200, 1300, 1400],
            ["Growth", "", "", (0.05, PERCENT), (0.08, PERCENT), (0.077, PERCENT)]);

        IReadOnlyList<WorkbookShownCell> before = facts.FilledBefore(["Inputs!F1", "Inputs!F2", "Inputs!F3"], perCell: 2);

        Assert.Equal(
            [
                new WorkbookShownCell("Inputs!E1", "FY26"), new WorkbookShownCell("Inputs!D1", "FY25"),
                new WorkbookShownCell("Inputs!E2", "1300"), new WorkbookShownCell("Inputs!D2", "1200"),
                new WorkbookShownCell("Inputs!E3", "8.00%"), new WorkbookShownCell("Inputs!D3", "5.00%"),
            ],
            before);
    }

    [Fact]
    public void ANewColumnAfterAnEmptyOne_IsHeadedInTheRowOfThePeriods_AndStandsBesideThem()
    {
        WorkbookFacts facts = Sheet(
            ["", "", "", "", "", "", "", "", "Growth (typed)"],
            ["", "", "", "", "", "", "", "", 0.03],
            ["", "Actual", "", "", "LTM", "", "Change", "", "Projection"],
            ["USD 000", ("FY Mar-24", FORMULA), ("FY Mar-25", FORMULA), ("FY Mar-26", FORMULA), ("n.a.", FORMULA), "", ("Mar-26 / Mar-25", FORMULA), "", "FY Mar-27"],
            ["Sales", 100, 110, 120, ("n.a.", FORMULA), "", (0.09, PERCENT), "", 124],
            ["Costs", 60, 66, 70, ("n.a.", FORMULA), "", (0.06, PERCENT), "", 72]);

        Assert.Equal(["FY Mar-24", "FY Mar-26", "LTM", "FY Mar-27", "FY Mar-27", null, null], Headings(facts, "B5", "D6", "E5", "I5", "I6", "I2", "I4"));
        Assert.Equal(
            [
                new WorkbookShownCell("Inputs!D4", "FY Mar-26"), new WorkbookShownCell("Inputs!C4", "FY Mar-25"),
                new WorkbookShownCell("Inputs!D5", "120"), new WorkbookShownCell("Inputs!C5", "110"),
            ],
            facts.FilledBefore(["Inputs!I1", "Inputs!I2", "Inputs!I3", "Inputs!I4", "Inputs!I5"], perCell: 2));
    }

    [Fact]
    public void AValueAfterAnEmptyColumn_UnderNoPeriod_StandsBesideNothing()
    {
        WorkbookFacts facts = Sheet(
            ["Case", "Low", "High"],
            ["Sales", 10, 20, "", 30]);

        Assert.Empty(facts.FilledBefore(["Inputs!E2"], perCell: 2));
    }

    [Fact]
    public void ALineOfWorkedOutTexts_IsNoRowOfHeadings_WithoutPeriods()
    {
        WorkbookFacts facts = Sheet(
            ["", "FY24", "FY25", "FY26"],
            ["Test", ("Met", FORMULA), ("Not met", FORMULA), ("n.a.", FORMULA)],
            ["Sales", 10, 20, 30]);

        Assert.Equal(["FY24", "FY26"], Headings(facts, "B3", "D3"));
    }

    [Theory]
    [InlineData("DSCR")]
    [InlineData("Minimum debt service coverage ratio (x)")]
    [InlineData("min_dscr")]
    [InlineData("Ratio de couverture du service de la dette")]
    [InlineData("نسبة تغطية خدمة الدين")]
    [InlineData("Net debt / EBITDA")]
    [InlineData("Endettement net, levier")]
    [InlineData("Covenant headroom")]
    [InlineData("Current ratio")]
    [InlineData("Final rating")]
    public void ARowThatALabelNamesAsACreditMeasure_IsReadFirst(string label)
    {
        WorkbookFacts facts = Sheet([label, (1.2, FORMULA), (1.3, FORMULA), 1.4]);

        Assert.Equal(["Inputs!B1", "Inputs!C1"], facts.CreditMeasureCells(max: 100, _ct));
    }

    [Theory]
    [InlineData("Operating costs")]
    [InlineData("Total debt service")]
    [InlineData("Land cover")]
    [InlineData("Current assets")]
    [InlineData("Operating profit")]
    [InlineData("Loan covenant fees")]
    public void ARowThatNamesNoCreditMeasure_IsNot(string label)
    {
        Assert.Empty(Sheet([label, (1.2, FORMULA)]).CreditMeasureCells(max: 100, _ct));
    }

    [Fact]
    public void ACreditMeasure_IsReadInItsPeriodColumns_WhenItHasAny()
    {
        WorkbookFacts facts = Sheet(
            ["Month", 1, 2, 3, 2026, 4],
            ["DSCR", (1.1, FORMULA), (1.2, FORMULA), (1.3, FORMULA), (1.4, FORMULA), (1.5, FORMULA)]);

        Assert.Equal(["Inputs!E2"], facts.CreditMeasureCells(max: 100, _ct));
    }

    [Fact]
    public void CreditMeasures_AreWholeRows_CoverFirst_UpToTheLimit_WithoutHiddenSheets()
    {
        object[][] rows = [["Leverage", (3.1, FORMULA), (3.2, FORMULA)], ["Interest cover", (4.1, FORMULA), (4.2, FORMULA)]];

        Assert.Equal(["Inputs!B2", "Inputs!C2", "Inputs!B1", "Inputs!C1"], Sheet(rows).CreditMeasureCells(max: 4, _ct));
        Assert.Equal(["Inputs!B2", "Inputs!C2"], Sheet(rows).CreditMeasureCells(max: 3, _ct));
        byte[] hidden = Rewrite(SheetBytes(rows), WORKBOOK, static xml => xml.Replace("name=\"Inputs\" sheetId", "name=\"Inputs\" state=\"hidden\" sheetId", StringComparison.Ordinal));
        Assert.Empty(WorkbookFacts.Read(hidden)!.CreditMeasureCells(max: 4, _ct));
    }

    [Fact]
    public void TheSearchForCreditMeasures_EndsAtTheFirstRowThatDoesNotFit()
    {
        WorkbookFacts facts = Sheet(["DSCR, loan 1", (1.1, FORMULA), (1.2, FORMULA)], ["DSCR, loan 2", (1.3, FORMULA), (1.4, FORMULA)], ["DSCR, loan 3", (1.5, FORMULA)]);

        Assert.Equal(["Inputs!B1", "Inputs!C1"], facts.CreditMeasureCells(max: 3, _ct));
    }

    [Fact]
    public void ASymbolInACreditMeasureRow_TakesNoPlaceOfAFigure_AndADashMayStillTurnIntoOne()
    {
        WorkbookFacts facts = Sheet(["DSCR", ("\u25B2", FORMULA), (1.2, FORMULA), ("-", FORMULA), ("\u2713", FORMULA)], ["Leverage", ("\u25BC", FORMULA)]);

        Assert.Equal(["Inputs!C1", "Inputs!D1"], facts.CreditMeasureCells(max: 100, _ct));
    }

    [Fact]
    public void ACoverRatio_IsReadBeforeTheThresholdItIsHeldAgainst()
    {
        WorkbookFacts facts = Sheet(["DSCR covenant threshold", (1.2, FORMULA)], ["Leverage", (3.1, FORMULA)], ["DSCR", (1.4, FORMULA)]);

        Assert.Equal(["Inputs!B3", "Inputs!B1", "Inputs!B2"], facts.CreditMeasureCells(max: 100, _ct));
    }

    [Fact]
    public void CreditMeasures_OfAWideModel_AreFoundWellWithinAStop()
    {
        const int COLUMNS = 360;
        object[][] rows =
        [
            ["Line", .. Enumerable.Range(1, COLUMNS).Select(static month => $"Month {month}")],
            .. Enumerable.Range(1, 480).Select(static row => (object[])[$"Line {row}", .. Enumerable.Range(1, COLUMNS).Select(column => (object)((row * 37 % 1013) + (column * 0.13)))]),
            .. Enumerable.Range(1, 20).Select(static row => (object[])[$"DSCR, loan {row}", .. Enumerable.Range(1, COLUMNS).Select(column => (object)(1 + (column * 0.01), FORMULA))]),
        ];
        WorkbookFacts facts = Sheet(rows);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        IReadOnlyList<string> cells = facts.CreditMeasureCells(max: 100, stop.Token);

        Assert.Equal(96, cells.Count);
        Assert.Equal(["Inputs!B482", "Inputs!C482"], cells.Take(2));
    }

    [Fact]
    public void ASearchForCreditMeasures_StopsWhenAsked()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        _ = Assert.Throws<OperationCanceledException>(() => Sheet(["DSCR", (1.2, FORMULA)]).CreditMeasureCells(max: 100, stop.Token));
    }

    private static IEnumerable<string?> Headings(WorkbookFacts facts, params string[] cells)
    {
        IReadOnlyDictionary<string, string> headings = facts.ColumnHeadings(cells.Select(static cell => "Inputs!" + cell));
        return cells.Select(cell => headings.GetValueOrDefault("Inputs!" + cell));
    }

    private static WorkbookFacts Sheet(params object[][] rows)
    {
        return WorkbookFacts.Read(SheetBytes(rows))!;
    }

    /// <summary>The test workbook with its first sheet holding <paramref name="rows"/>: a text, a number, a number with the style it is shown in, or either with <see cref="FORMULA"/>. An empty text leaves the cell out.</summary>
    private static byte[] SheetBytes(object[][] rows)
    {
        var data = new StringBuilder();
        for (int row = 0; row < rows.Length; row++)
        {
            _ = data.Append(CultureInfo.InvariantCulture, $"<row r=\"{row + 1}\">");
            for (int column = 0; column < rows[row].Length; column++)
            {
                string reference = new CellPosition(column + 1, row + 1).Name;
                _ = rows[row][column] switch
                {
                    "" => data,
                    string text => data.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" t=\"inlineStr\"><is><t>{text}</t></is></c>"),
                    (string result, FORMULA) => data.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" t=\"str\"><f>1+1</f><v>{result}</v></c>"),
                    (double number, FORMULA) => data.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\"><f>1+1</f><v>{number}</v></c>"),
                    (double number, string style) => data.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" s=\"{style}\"><v>{number}</v></c>"),
                    (int number, string style) => data.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" s=\"{style}\"><v>{number}</v></c>"),
                    object number => data.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\"><v>{number}</v></c>"),
                };
            }

            _ = data.Append("</row>");
        }

        byte[] dated = Rewrite(Original(), STYLES, static xml => xml.Replace("</cellXfs>", "<xf numFmtId=\"14\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/></cellXfs>", StringComparison.Ordinal));
        return Rewrite(dated, INPUTS, xml => Regex.Replace(xml, "<sheetData>.*</sheetData>", $"<sheetData>{data}</sheetData>", RegexOptions.Singleline));
    }

    private static byte[] Original()
    {
        return File.ReadAllBytes(Path.Combine("TestResources", "CellCheck", "original.xlsm"));
    }

    private static byte[] Rewrite(byte[] package, string part, Func<string, string> change)
    {
        using var stream = new MemoryStream();
        stream.Write(package);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.GetEntry(part)!;
            string before;
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
            {
                before = reader.ReadToEnd();
            }

            string after = change(before);
            Assert.NotEqual(before, after);
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(part).Open(), new UTF8Encoding(false));
            writer.Write(after);
        }

        return stream.ToArray();
    }
}
