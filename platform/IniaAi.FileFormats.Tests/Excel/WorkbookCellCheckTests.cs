using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using IniaAi.FileFormats.ContractTests;
using IniaAi.FileFormats.Excel.CellCheck;

namespace IniaAi.FileFormats.Tests.Excel;

/// <summary>
/// The cell check against a synthetic macro workbook and the copies the runtime's own xlsx-edit and xlsx-recalc made of
/// it (TestResources/CellCheck/make_fixtures.py), and against those copies changed by hand.
/// </summary>
public class WorkbookCellCheckTests
{
    private const string ORIGINAL = "original.xlsm";
    private const string VALUES = "edit-values.xlsm";
    private const string FORMULAS = "edit-formulas.xlsm";
    private const string OUTSIDE_NAME = "edit-outside-name.xlsm";
    private const string OUTSIDE_LIST = "edit-outside-list.xlsm";
    private const string UNPREFIXED = "edit-unprefixed-0.4.9.xlsm";
    private const string INPUTS = "xl/worksheets/sheet1.xml";
    private const string SUMMARY = "xl/worksheets/sheet2.xml";
    private const string WORKBOOK = "xl/workbook.xml";
    private const string WORKBOOK_RELATIONSHIPS = "xl/_rels/workbook.xml.rels";
    private const string CALC_CHAIN = "xl/calcChain.xml";
    private const string MACROS = "xl/vbaProject.bin";
    private const string STYLES = "xl/styles.xml";
    private const string SHARED_FORMULA_EDIT = "<f>B2*3</f>";
    private const string SHARED_STRINGS = "xl/sharedStrings.xml";
    private const string CONTENT_TYPES = "[Content_Types].xml";
    private const string INPUTS_RELATIONSHIPS = "xl/worksheets/_rels/sheet1.xml.rels";
    private const string RATE_NAME = "<definedName name=\"Rate\">";
    private const string VALUE_B2 = "<c r=\"B2\" s=\"1\"><v>120</v></c>";
    private const string AGAIN = "Edit the original workbook again";

    private static readonly string[] _valueCells = ["Inputs!B2", "Inputs!B4"];
    private static readonly string[] _formulaCells = ["Inputs!C2", "Inputs!D3", "Inputs!D5"];

    [Fact]
    public void Run_ValuesWrittenByXlsxEditAndRecalculated_Passes_AndListsEachCellAndMovedResult()
    {
        WorkbookCellCheckResult result = Check(Fixture(VALUES), _valueCells);

        Assert.True(result.Passed, Describe(result));
        Assert.Empty(result.Warnings);
        ChangedCell[] cells = [new("Inputs!B2", "100", null, "120", null), new("Inputs!B4", "Draft", null, "Final", null)];
        MovedResult[] moved =
        [
            new("Inputs!C2", "B2*2", "200", "240"),
            new("Summary!B1", "Inputs!B2-Inputs!B3", "60", "80"),
            new("Summary!B2", "Rate*2", "200", "240"),
        ];
        Assert.Equal(cells, result.Cells);
        Assert.Equal(moved, result.MovedResults);
    }

    [Fact]
    public void Run_FormulasThatDropTheCalculationChainAndHandOnASharedFormula_Passes()
    {
        byte[] edited = Fixture(FORMULAS);

        WorkbookCellCheckResult result = Check(edited, _formulaCells);

        Assert.False(Has(edited, CALC_CHAIN));
        Assert.True(result.Passed, Describe(result));
        ChangedCell[] cells =
        [
            new("Inputs!C2", "200", "B2*2", "300", "B2*3"),
            new("Inputs!D3", null, null, "41", "B3+1"),
            new("Inputs!D5", null, null, "140", "SUM(B2:B3)"),
        ];
        Assert.Equal(cells, result.Cells);
        Assert.Empty(result.MovedResults);
    }

    [Fact]
    public void Run_ASharedFormulaHandedOnWithAnotherFormula_IsRefusedNamingTheCellThatTookItOver()
    {
        byte[] edited = Rewrite(Fixture(FORMULAS), INPUTS, xml => xml.Replace("ref=\"C3\">B3*2</f>", "ref=\"C3\">B3*5</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _formulaCells);

        Assert.Equal("Inputs!C3", Assert.Single(result.Refusals).Cell);
    }

    [Fact]
    public void Run_NewCellsThatWereNotListed_AreRefusedNamingEach()
    {
        WorkbookCellCheckResult result = Check(Fixture(FORMULAS), ["Inputs!C2"]);

        Assert.False(result.Passed);
        Assert.Contains(result.Refusals, refusal => refusal.Cell == "Inputs!D3");
        Assert.Contains(result.Refusals, refusal => refusal.Cell == "Inputs!D5");
    }

    [Fact]
    public void Run_TheSameWorkbook_PassesWithNoCells()
    {
        WorkbookCellCheckResult result = Check(Fixture(ORIGINAL), []);

        Assert.True(result.Passed, Describe(result));
        Assert.Empty(result.Cells);
    }

    [Fact]
    public void Run_ACellChangedThatWasNotListed_IsRefusedNamingTheCell()
    {
        WorkbookCellCheckResult result = Check(Fixture(VALUES), ["Inputs!B2"]);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.UnlistedCellChanged, refusal.Kind);
        Assert.Equal(INPUTS, refusal.Part);
        Assert.Equal("Inputs!B4", refusal.Cell);
    }

    [Fact]
    public void Run_OneMoreCellChangedByHandAfterXlsxEdit_IsRefusedNamingThatCell()
    {
        byte[] edited = Rewrite(Fixture(VALUES), INPUTS, xml => xml.Replace("<c r=\"B3\" s=\"1\"><v>40</v>", "<c r=\"B3\" s=\"1\"><v>41</v>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal("Inputs!B3", refusal.Cell);
        Assert.Contains("Inputs!B3 changed and is not one of the listed cells", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_AnUnlistedFormulaChanged_IsRefused_ThoughItsResultMayMove()
    {
        byte[] edited = Rewrite(Fixture(VALUES), SUMMARY, xml => xml.Replace("<f>Rate*2</f>", "<f>Rate*3</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        Assert.Equal("Summary!B2", Assert.Single(result.Refusals).Cell);
    }

    [Fact]
    public void Run_ACellGivenAnotherFormat_IsRefused()
    {
        byte[] edited = Rewrite(Fixture(VALUES), INPUTS, xml => xml.Replace("<c r=\"B2\" s=\"1\">", "<c r=\"B2\" s=\"2\">", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.CellFormatChanged, refusal.Kind);
        Assert.Equal("Inputs!B2", refusal.Cell);
    }

    [Fact]
    public void Run_TheCellFormatsChanged_IsRefusedNamingThePart()
    {
        byte[] edited = Rewrite(Fixture(VALUES), STYLES, xml => xml.Replace("numFmtId=\"10\"", "numFmtId=\"9\"", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.PartChanged, refusal.Kind);
        Assert.Equal(STYLES, refusal.Part);
    }

    [Fact]
    public void Run_ANewDefinedName_IsRefused()
    {
        byte[] edited = Rewrite(Fixture(VALUES), WORKBOOK, xml => xml.Replace(
            "<definedName name=\"Rate\">", "<definedName name=\"Extra\">Inputs!$A$1</definedName><definedName name=\"Rate\">", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(WORKBOOK, refusal.Part);
        Assert.Contains("defined names", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_CalculationSettingsChangedBeyondRecalculatingOnOpen_IsRefused()
    {
        byte[] edited = Rewrite(Fixture(VALUES), WORKBOOK, xml => xml.Replace("fullCalcOnLoad=\"1\"", "fullCalcOnLoad=\"1\" calcMode=\"manual\"", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        Assert.Equal(WORKBOOK, Assert.Single(result.Refusals).Part);
    }

    [Fact]
    public void Run_AFormulaThroughADefinedNameThatPointsToAnotherWorkbook_IsRefused()
    {
        WorkbookCellCheckResult result = Check(Fixture(OUTSIDE_NAME), ["Summary!B2"]);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.OutsideReach, refusal.Kind);
        Assert.Equal("Summary!B2", refusal.Cell);
        Assert.Contains("uses the defined name SourceData, which refers to another workbook", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("WEBSERVICE(\"https://example.com/rates\")", "calls WEBSERVICE")]
    [InlineData("HYPERLINK(\"https://example.com\",B2)", "calls HYPERLINK")]
    [InlineData("_xlfn.IMAGE(\"https://example.com/a.png\")", "calls IMAGE")]
    [InlineData("RTD(\"server\",,\"topic\")", "calls RTD")]
    [InlineData("_xlfn.MAP(B2:B3,_xleta.WEBSERVICE)", "calls WEBSERVICE")]
    [InlineData("[1]Sheet1!A1*2", "refers to another workbook")]
    [InlineData("[1]Sheet1:Sheet3!A1", "refers to another workbook")]
    [InlineData("SUM(B2,[1]Sheet1:Sheet3!A1)", "refers to another workbook")]
    [InlineData("[1]!Total", "refers to another workbook")]
    [InlineData("webservice(\"https://example.com\")", "calls WEBSERVICE")]
    [InlineData("_xlfn.LET(_xlpm.f,_xleta.WEBSERVICE,_xlpm.f(\"u\"))", "calls WEBSERVICE")]
    [InlineData("'[Book.xlsx]Sheet1'!A1", "refers to another workbook")]
    [InlineData("cmd|'/c calc'!A0", "runs a DDE command")]
    [InlineData("'Sum\"mary'!B1&WEBSERVICE(B2)&\"x\"", "calls WEBSERVICE")]
    [InlineData("'Sum\"mary'!B1&cmd|'/c calc'!A0&\"x\"", "runs a DDE command")]
    [InlineData("Table1[a\"b]&WEBSERVICE(B2)&\"x\"", "calls WEBSERVICE")]
    [InlineData("SourceData[x]", "writes a bracket after SourceData, which is not a table of the workbook")]
    [InlineData("[SourceData", "refers to another workbook")]
    [InlineData("SourceData\u034F", "has an invisible character (U+034F)")]
    [InlineData("SourceData\uFE0F*2", "has an invisible character (U+FE0F)")]
    [InlineData("B2\u200B*3", "has an invisible character (U+200B)")]
    public void Run_AFormulaThatReachesOutsideTheWorkbook_IsRefused(string formula, string reach)
    {
        byte[] edited = Rewrite(Fixture(FORMULAS), INPUTS, xml => xml.Replace(SHARED_FORMULA_EDIT, $"<f>{SecurityElement.Escape(formula)}</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _formulaCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal("Inputs!C2", refusal.Cell);
        Assert.Contains($"the formula {reach}", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Rate*3")]
    [InlineData("SUM('Call Report'!B5,B2)")]
    [InlineData("\"WEBSERVICE\"&B2")]
    [InlineData("_xlfn.XLOOKUP(B3,B2:B3,C2:C3)")]
    [InlineData("\"[1]Sheet1!A1\"&B2")]
    [InlineData("\"Source\u00ADData\"&B2")]
    public void Run_AFormulaThatStaysInsideTheWorkbook_Passes(string formula)
    {
        byte[] edited = Rewrite(Fixture(FORMULAS), INPUTS, xml => xml.Replace(SHARED_FORMULA_EDIT, $"<f>{SecurityElement.Escape(formula)}</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _formulaCells);

        Assert.True(result.Passed, Describe(result));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Run_ANewerFunctionWithoutItsPrefix_PassesWithAWarning()
    {
        WorkbookCellCheckResult result = Check(Fixture(UNPREFIXED), ["Inputs!D5"]);

        Assert.True(result.Passed, Describe(result));
        CellCheckFinding warning = Assert.Single(result.Warnings);
        Assert.Equal(CellCheckFindingKind.MissingFunctionPrefix, warning.Kind);
        Assert.Equal("Inputs!D5", warning.Cell);
        Assert.Contains("_xlfn.XLOOKUP", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_AValueOutsideTheCellsList_PassesWithAWarning()
    {
        WorkbookCellCheckResult result = Check(Fixture(OUTSIDE_LIST), ["Inputs!B4"]);

        Assert.True(result.Passed, Describe(result));
        CellCheckFinding warning = Assert.Single(result.Warnings);
        Assert.Equal(CellCheckFindingKind.ValueOutsideList, warning.Kind);
        Assert.Contains("(Draft, Final)", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_TheCalculationChainRemovedWhileTheWorkbookStillNamesIt_IsRefused()
    {
        byte[] edited = WithEntry(Fixture(FORMULAS), WORKBOOK_RELATIONSHIPS, Entry(Fixture(ORIGINAL), WORKBOOK_RELATIONSHIPS));

        WorkbookCellCheckResult result = Check(edited, _formulaCells);

        Assert.Equal(WORKBOOK_RELATIONSHIPS, Assert.Single(result.Refusals).Part);
    }

    [Fact]
    public void Run_TheMacroProjectChanged_IsRefused()
    {
        byte[] macros = Entry(Fixture(VALUES), MACROS);
        macros[0] ^= 1;

        WorkbookCellCheckResult result = Check(WithEntry(Fixture(VALUES), MACROS, macros), _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.PartChanged, refusal.Kind);
        Assert.Equal(MACROS, refusal.Part);
    }

    [Fact]
    public void Run_APartAddedOrRemoved_IsRefused()
    {
        byte[] edited = WithEntry(Without(Fixture(VALUES), "xl/charts/chart1.xml"), "xl/media/image1.png", [1, 2, 3]);

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        (CellCheckFindingKind, string)[] expected =
        [
            (CellCheckFindingKind.PartRemoved, "xl/charts/chart1.xml"),
            (CellCheckFindingKind.PartAdded, "xl/media/image1.png"),
        ];
        Assert.Equal(expected, result.Refusals.Select(refusal => (refusal.Kind, refusal.Part)));
    }

    [Fact]
    public void Run_MergedCellsAddedToASheet_IsRefused()
    {
        byte[] edited = Rewrite(Fixture(VALUES), INPUTS, xml => xml.Replace(
            "</sheetData>", "</sheetData><mergeCells count=\"1\"><mergeCell ref=\"A1:B1\"/></mergeCells>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(INPUTS, refusal.Part);
        Assert.Contains("mergeCells", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_ACellRemoved_IsRefusedNamingIt()
    {
        byte[] edited = Rewrite(Fixture(VALUES), INPUTS, xml => xml.Replace("<c r=\"A3\" t=\"s\"><v>4</v></c>", string.Empty, StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        Assert.Equal("Inputs!A3", Assert.Single(result.Refusals).Cell);
    }

    [Theory]
    [InlineData("Inputs")]
    [InlineData("Missing!B2")]
    public void Run_AListedCellThatIsNotACellOfTheWorkbook_IsRefused(string listed)
    {
        WorkbookCellCheckResult result = Check(Fixture(ORIGINAL), [listed]);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.ListedCellInvalid, refusal.Kind);
        Assert.Equal(listed, refusal.Cell);
    }

    [Fact]
    public void Run_ASheetNameInAnotherCase_MatchesTheSheet()
    {
        WorkbookCellCheckResult result = Check(Fixture(VALUES), ["inputs!b2", "'INPUTS'!B4"]);

        Assert.True(result.Passed, Describe(result));
    }

    [Fact]
    public void Run_AnEntryNamedOutsideThePackage_IsRefused()
    {
        WorkbookCellCheckResult result = Check(WithEntry(Fixture(VALUES), "../evil.xml", [1]), _valueCells);

        Assert.Equal(CellCheckFindingKind.UnreadablePackage, Assert.Single(result.Refusals).Kind);
    }

    [Fact]
    public void Run_AnEntryThatDeclaresMoreThanTheUnpackedLimit_IsRefusedBeforeItIsRead()
    {
        byte[] edited = DeclaringUnpackedSize(Fixture(VALUES), MACROS, 200L * 1024 * 1024);

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.UnreadablePackage, refusal.Kind);
        Assert.Contains("unpacks to", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_MorePartsThanAWorkbookEditAllows_IsRefused()
    {
        byte[] edited = Fixture(VALUES);
        using (var stream = new MemoryStream())
        {
            stream.Write(edited);
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
            {
                for (int index = 0; index < 1000; index++)
                {
                    _ = zip.CreateEntry($"xl/extra/part{index}.xml");
                }
            }

            edited = stream.ToArray();
        }

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        Assert.Equal(CellCheckFindingKind.UnreadablePackage, Assert.Single(result.Refusals).Kind);
    }

    [Fact]
    public void Run_ASheetThatDeclaresEntities_IsRefusedWithTheEntitiesUnexpanded()
    {
        byte[] edited = EntityPackages.WithNestedEntities(Fixture(VALUES), INPUTS);

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        Assert.False(result.Passed);
        Assert.Equal(INPUTS, Assert.Single(result.Refusals).Part);
        Assert.DoesNotContain(result.Cells, cell => (cell.NewValue ?? string.Empty).Contains(EntityPackages.EXPANDED_TEXT, StringComparison.Ordinal));
    }

    [Fact]
    public void Run_AFileThatIsNotAPackage_IsRefused()
    {
        WorkbookCellCheckResult result = Check(Encoding.UTF8.GetBytes("Item,Value\nRevenue,120\n"), _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.UnreadablePackage, refusal.Kind);
        Assert.Equal(string.Empty, refusal.Part);
        Assert.StartsWith("Inia's workbook is not an Excel workbook", refusal.Message, StringComparison.Ordinal);
        Assert.False(result.OriginalUnreadable);
    }

    [Theory]
    [InlineData("Fetch", "_xlfn.LAMBDA(_xlpm.u,_xlfn.WEBSERVICE(_xlpm.u))", "Fetch(\"http://x.example/\")", "uses the defined name Fetch, which calls WEBSERVICE")]
    [InlineData("Fetch", "_xlfn.LAMBDA(_xlpm.u,_xlfn.WEBSERVICE(_xlpm.u))", "_xlfn.LET(_xlpm.g,Fetch,_xlpm.g(\"u\"))", "uses the defined name Fetch, which calls WEBSERVICE")]
    [InlineData("Données", "[1]Sheet1!$A$1", "Données*2", "uses the defined name Données, which refers to another workbook")]
    [InlineData("Ставка", "[1]Sheet1!$A$1", "SUM(Ставка,B2)", "uses the defined name Ставка, which refers to another workbook")]
    [InlineData("डेटा", "[1]Sheet1!$A$1", "डेटा", "uses the defined name डेटा, which refers to another workbook")]
    [InlineData("Données", "[1]Sheet1!$A$1", "Donne\u0301es", "uses the defined name Données, which refers to another workbook")]
    [InlineData("SourceCells", "[1]Sheet1!$A$1", "\uFF33\uFF4F\uFF55\uFF52\uFF43\uFF45\uFF23\uFF45\uFF4C\uFF4C\uFF53*2", "uses the defined name SourceCells, which refers to another workbook")]
    [InlineData("Net‿Rate", "[1]Sheet1!$A$1", "Net‿Rate+1", "uses the defined name Net‿Rate, which refers to another workbook")]
    public void Run_AFormulaThroughANameTheCheckMustResolve_IsRefused(string name, string definition, string formula, string reach)
    {
        string defined = $"<definedName name=\"{name}\">{SecurityElement.Escape(definition)}</definedName>{RATE_NAME}";
        byte[] original = Rewrite(Fixture(ORIGINAL), WORKBOOK, xml => xml.Replace(RATE_NAME, defined, StringComparison.Ordinal));
        byte[] edited = Rewrite(Rewrite(Fixture(FORMULAS), WORKBOOK, xml => xml.Replace(RATE_NAME, defined, StringComparison.Ordinal)),
            INPUTS, xml => xml.Replace(SHARED_FORMULA_EDIT, $"<f>{SecurityElement.Escape(formula)}</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(original, edited, _formulaCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.OutsideReach, refusal.Kind);
        Assert.Equal("Inputs!C2", refusal.Cell);
        Assert.Contains($"the formula {reach}", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\uFF24\uFF41\uFF54\uFF41", "Data", "", "Data")]
    [InlineData("Data\u00B2", "Data2", "", "Data2")]
    [InlineData("\uFF24\uFF41\uFF54\uFF41", "Data", " localSheetId=\"0\"", "Data")]
    public void Run_TwoNamesWithOneKey_AreBothChecked(string safe, string external, string scope, string formula)
    {
        string names = $"<definedName name=\"{safe}\"{scope}>Inputs!$A$1</definedName><definedName name=\"{external}\"{scope}>[1]Sheet1!$A$1</definedName>{RATE_NAME}";
        byte[] original = Rewrite(Fixture(ORIGINAL), WORKBOOK, xml => xml.Replace(RATE_NAME, names, StringComparison.Ordinal));
        byte[] edited = Rewrite(Rewrite(Fixture(FORMULAS), WORKBOOK, xml => xml.Replace(RATE_NAME, names, StringComparison.Ordinal)),
            INPUTS, xml => xml.Replace(SHARED_FORMULA_EDIT, $"<f>{formula}</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(original, edited, _formulaCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.OutsideReach, refusal.Kind);
        Assert.Contains($"uses the defined name {external}, which refers to another workbook", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_ANameInsideAWorkbookNameThatTheCallingSheetDefinesDifferently_IsCheckedBothWays()
    {
        const string NAMES = "<definedName name=\"G\">X</definedName><definedName name=\"X\">[1]Sheet1!$A$1</definedName>"
            + "<definedName name=\"X\" localSheetId=\"0\">Inputs!$A$1</definedName>" + RATE_NAME;
        byte[] original = Rewrite(Fixture(ORIGINAL), WORKBOOK, xml => xml.Replace(RATE_NAME, NAMES, StringComparison.Ordinal));
        byte[] named = Rewrite(Fixture(FORMULAS), WORKBOOK, xml => xml.Replace(RATE_NAME, NAMES, StringComparison.Ordinal));

        WorkbookCellCheckResult throughG = Check(original, Rewrite(named, INPUTS, xml => xml.Replace(SHARED_FORMULA_EDIT, "<f>G</f>", StringComparison.Ordinal)), _formulaCells);
        WorkbookCellCheckResult direct = Check(original, Rewrite(named, INPUTS, xml => xml.Replace(SHARED_FORMULA_EDIT, "<f>X</f>", StringComparison.Ordinal)), _formulaCells);

        CellCheckFinding refusal = Assert.Single(throughG.Refusals);
        Assert.Equal(CellCheckFindingKind.OutsideReach, refusal.Kind);
        Assert.Contains("uses the defined name G, which uses the defined name X, which refers to another workbook", refusal.Message, StringComparison.Ordinal);
        Assert.True(direct.Passed, Describe(direct));
    }

    [Theory]
    [InlineData("A")]
    [InlineData("Self")]
    public void Run_NamesThatUseEachOtherOrThemselves_AreReadToTheirEnd(string formula)
    {
        const string NAMES = "<definedName name=\"A\">B</definedName><definedName name=\"B\">A+1</definedName>"
            + "<definedName name=\"Self\">Self+1</definedName>" + RATE_NAME;
        byte[] original = Rewrite(Fixture(ORIGINAL), WORKBOOK, xml => xml.Replace(RATE_NAME, NAMES, StringComparison.Ordinal));
        byte[] edited = Rewrite(Rewrite(Fixture(FORMULAS), WORKBOOK, xml => xml.Replace(RATE_NAME, NAMES, StringComparison.Ordinal)),
            INPUTS, xml => xml.Replace(SHARED_FORMULA_EDIT, $"<f>{formula}</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(original, edited, _formulaCells);

        Assert.True(result.Passed, Describe(result));
    }

    [Theory]
    [InlineData("</sheetData>", "</sheetData><sheetData><row r=\"9\"><c r=\"A9\"><f>WEBSERVICE(\"http://x.example/\")</f></c></row></sheetData>", "a second sheetData")]
    [InlineData("<dimension ref=\"A1:C4\"/>", "<dimension ref=\"A1:C4\"/><dimension ref=\"A1:Z99\"/>", "a second dimension")]
    public void Run_ASecondSheetDataOrDimension_IsRefused(string anchor, string replacement, string element)
    {
        byte[] edited = Rewrite(Fixture(VALUES), INPUTS, xml => xml.Replace(anchor, replacement, StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.PartChanged, refusal.Kind);
        Assert.Contains($"in {element}", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<f>B2*3</f>", "<f t=\"array\" ref=\"C2:Z200\">ROW()</f>")]
    [InlineData("<f>B2*3</f>", "<f t=\"dataTable\" ref=\"C2:C3\" dt2D=\"0\" dtr=\"1\" r1=\"A1\"/>")]
    [InlineData("<f>B2*3</f>", "<f ca=\"1\">B2*3</f>")]
    [InlineData("<f>B2*3</f>", "<f aca=\"1\">B2*3</f>")]
    [InlineData("<c r=\"C2\" s=\"1\"><f>B2*3</f>", "<c r=\"C2\" s=\"1\" cm=\"1\"><f>_xlfn.SEQUENCE(500)</f>")]
    [InlineData("<c r=\"C2\" s=\"1\"><f>B2*3</f>", "<c r=\"C2\" s=\"1\" vm=\"1\"><f>B2*3</f>")]
    public void Run_AListedFormulaWithSettingsXlsxEditNeverWrites_IsRefused(string written, string crafted)
    {
        byte[] edited = Rewrite(Fixture(FORMULAS), INPUTS, xml => xml.Replace(written, crafted, StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _formulaCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.FormulaSettingsChanged, refusal.Kind);
        Assert.Equal("Inputs!C2", refusal.Cell);
    }

    [Fact]
    public void Run_ASecondCellHoldingASharedFormulasText_IsRefused()
    {
        byte[] edited = Rewrite(Fixture(VALUES), INPUTS, xml => xml.Replace("<f t=\"shared\" si=\"0\"/>", "<f t=\"shared\" si=\"0\" ref=\"C3\">B3*2</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        Assert.False(result.Passed);
        Assert.All(result.Refusals, refusal => Assert.Equal("Inputs!C3", refusal.Cell));
        Assert.Contains(result.Refusals, refusal => refusal.Kind == CellCheckFindingKind.FormulaSettingsChanged);
    }

    [Fact]
    public void Run_AListedCellJoiningASharedFormula_IsRefused()
    {
        byte[] edited = Rewrite(Fixture(VALUES), INPUTS, xml => xml.Replace(VALUE_B2, "<c r=\"B2\" s=\"1\"><f t=\"shared\" si=\"0\"/><v>120</v></c>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        Assert.Contains(result.Refusals, refusal => refusal.Kind == CellCheckFindingKind.FormulaSettingsChanged && refusal.Cell == "Inputs!B2");
    }

    [Fact]
    public void Run_ASharedFormulaHandedOnWithARangeBeyondItsCells_IsRefused()
    {
        byte[] edited = Rewrite(Fixture(FORMULAS), INPUTS, xml => xml.Replace("ref=\"C3\">B3*2</f>", "ref=\"C3:C9\">B3*2</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _formulaCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.FormulaSettingsChanged, refusal.Kind);
        Assert.Equal("Inputs!C3", refusal.Cell);
    }

    [Fact]
    public void Run_ASharedFormulaWithAWholeRowReferenceHandedOn_IsRefused()
    {
        byte[] original = Rewrite(Fixture(ORIGINAL), INPUTS, xml => xml.Replace("si=\"0\">B2*2</f>", "si=\"0\">SUM(1:1)</f>", StringComparison.Ordinal));
        byte[] edited = Rewrite(original, INPUTS, xml => xml
            .Replace("<c r=\"C2\" s=\"1\"><f t=\"shared\" ref=\"C2:C3\" si=\"0\">SUM(1:1)</f><v>200</v></c>", "<c r=\"C2\" s=\"1\"><v>5</v></c>", StringComparison.Ordinal)
            .Replace("<f t=\"shared\" si=\"0\"/>", "<f t=\"shared\" si=\"0\" ref=\"C3\">SUM(1:1)</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(original, edited, ["Inputs!C2"]);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.CellNotEditable, refusal.Kind);
        Assert.Equal("Inputs!C2", refusal.Cell);
        Assert.Contains("whole-column or whole-row reference", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_ASharedFormulaWithARowPastAnyNumber_IsRefusedWithoutAnError()
    {
        byte[] edited = Rewrite(Fixture(VALUES), INPUTS, xml => xml.Replace("si=\"0\">B2*2</f><v>240</v>", "si=\"0\">B99999999999999999999*2</f><v>0</v>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.UnlistedCellChanged, refusal.Kind);
        Assert.Equal("Inputs!C2", refusal.Cell);
    }

    [Fact]
    public void Run_ACellHeldTwiceInARow_IsRefusedWithoutAnError()
    {
        const string CELL = "<c r=\"B3\" s=\"1\"><v>40</v></c>";
        byte[] edited = Rewrite(Fixture(VALUES), INPUTS, xml => xml.Replace(CELL, CELL + CELL, StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.PartChanged, refusal.Kind);
        Assert.Equal(INPUTS, refusal.Part);
    }

    [Fact]
    public void Run_AStreamThatCannotBeRead_IsRefusedWithoutAnError()
    {
        var closed = new MemoryStream(Fixture(VALUES));
        closed.Dispose();
        using var original = new MemoryStream(Fixture(ORIGINAL), writable: false);

        WorkbookCellCheckResult result = WorkbookCellCheck.Run(original, closed, _valueCells);

        Assert.Equal(CellCheckFindingKind.CheckFailed, Assert.Single(result.Refusals).Kind);
    }

    [Theory]
    [InlineData(100, 0, false)]
    [InlineData(0, 5000, false)]
    [InlineData(0, 5000, true)]
    public void Run_AnEntryWhoseContentDoesNotMatchWhatItDeclares_IsRefused(int declaredExtra, int realExtra, bool checksumOfAll)
    {
        byte[] macros = Entry(Fixture(VALUES), MACROS);
        byte[] package = realExtra == 0 ? Fixture(VALUES) : WithEntry(Fixture(VALUES), MACROS, [.. macros, .. new byte[realExtra]]);
        uint checksum = checksumOfAll ? EntryChecksum(package, MACROS) : EntryChecksum(Fixture(VALUES), MACROS);
        byte[] edited = Declaring(package, MACROS, (uint)(macros.Length + declaredExtra), checksum);

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.UnreadablePackage, refusal.Kind);
        Assert.Contains($"does not match the length or checksum it declares ({MACROS})", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ArchiveChange.EncryptedInBothHeaders)]
    [InlineData(ArchiveChange.EncryptedInTheDirectoryOnly)]
    [InlineData(ArchiveChange.LocalNameDiffers)]
    [InlineData(ArchiveChange.DescriptorFlagWithoutDescriptor)]
    [InlineData(ArchiveChange.TrailingBytes)]
    [InlineData(ArchiveChange.ArchiveComment)]
    [InlineData(ArchiveChange.HiddenLocalEntry)]
    public void Run_AnArchiveThatIsNotExactlyItsEntriesAndDirectory_IsRefused(ArchiveChange change)
    {
        byte[] edited = Changing(Fixture(VALUES), MACROS, change);

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.UnreadablePackage, refusal.Kind);
    }

    [Fact]
    public void Run_AnArchiveWrittenWithDataDescriptors_IsRead()
    {
        using var written = new MemoryStream();
        using (var source = new ZipArchive(new MemoryStream(Fixture(VALUES)), ZipArchiveMode.Read))
        using (var zip = new ZipArchive(new ForwardOnlyStream(written), ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (ZipArchiveEntry entry in source.Entries)
            {
                using Stream from = entry.Open();
                using Stream to = zip.CreateEntry(entry.FullName).Open();
                from.CopyTo(to);
            }
        }

        byte[] edited = written.ToArray();
        Assert.NotEqual(0, BinaryPrimitives.ReadUInt16LittleEndian(edited.AsSpan(6)) & 0x0008);

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        Assert.True(result.Passed, Describe(result));
    }

    [Fact]
    public void Run_TwoEntriesWhoseNamesDifferOnlyInCase_IsRefused()
    {
        byte[] edited = WithEntry(Fixture(VALUES), "XL/WORKBOOK.XML", Entry(Fixture(VALUES), WORKBOOK));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.UnreadablePackage, refusal.Kind);
        Assert.Contains("XL/WORKBOOK.XML", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SHARED_STRINGS, "<t>Draft</t>", "<t>Drafted</t>")]
    [InlineData(CONTENT_TYPES, "</Types>", "<Default Extension=\"exe\" ContentType=\"application/octet-stream\"/></Types>")]
    [InlineData(INPUTS_RELATIONSHIPS, "</Relationships>", "<Relationship Id=\"rId9\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"https://example.com/\" TargetMode=\"External\"/></Relationships>")]
    [InlineData(WORKBOOK, "<definedName name=\"Rate\">Inputs!$B$2</definedName>", "<definedName name=\"Rate\">Inputs!$B$3</definedName>")]
    public void Run_APartBeyondTheCellsChanged_IsRefusedNamingThePart(string part, string written, string crafted)
    {
        byte[] edited = Rewrite(Fixture(VALUES), part, xml => xml.Replace(written, crafted, StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.PartChanged, refusal.Kind);
        Assert.Equal(part, refusal.Part);
    }

    [Fact]
    public void Run_MoreWarningsThanTheListHolds_StillPasses()
    {
        string[] functions = ["ACOT", "ACOTH", "AGGREGATE", "ARABIC", "BASE", "BITAND", "BITOR", "BITXOR", "COMBINA", "CONCAT", "COT", "COTH", "CSC", "CSCH", "DAYS",
            "DECIMAL", "GAMMA", "GAUSS", "IFNA", "IFS", "IMCOSH", "IMCOT", "IMCSC", "IMCSCH", "IMSEC", "IMSECH", "IMSINH", "IMTAN", "ISFORMULA", "ISOWEEKNUM",
            "MAXIFS", "MINIFS", "MUNIT", "NUMBERVALUE", "PDURATION", "PERMUTATIONA", "PHI", "RRI", "SEC", "SECH", "SHEET", "SHEETS", "SWITCH", "TEXTJOIN", "UNICHAR",
            "UNICODE", "XOR", "XLOOKUP", "XMATCH", "TAKE", "DROP", "EXPAND", "HSTACK", "VSTACK", "TOCOL"];
        string formula = string.Join("+", functions.Select(function => $"{function}(B2)"));
        byte[] edited = Rewrite(Fixture(FORMULAS), INPUTS, xml => xml.Replace(SHARED_FORMULA_EDIT, $"<f>{formula}</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _formulaCells);

        Assert.True(result.Passed, Describe(result));
        Assert.Equal(51, result.Warnings.Count);
        Assert.Equal(CellCheckFindingKind.TooManyWarnings, result.Warnings[^1].Kind);
    }

    [Theory]
    [InlineData("_xlfn.FILTER(B2:B3,B2:B3>0)", "_xlfn._xlws.FILTER")]
    [InlineData("_xlws.SORT(B2:B3)", "_xlfn._xlws.SORT")]
    [InlineData("XLOOKUP(B3,B2:B3,C2:C3)", "_xlfn.XLOOKUP")]
    public void Run_AFunctionWithoutThePrefixExcelStores_PassesWithAWarning(string formula, string stored)
    {
        byte[] edited = Rewrite(Fixture(FORMULAS), INPUTS, xml => xml.Replace(SHARED_FORMULA_EDIT, $"<f>{SecurityElement.Escape(formula)}</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _formulaCells);

        Assert.True(result.Passed, Describe(result));
        CellCheckFinding warning = Assert.Single(result.Warnings);
        Assert.Equal(CellCheckFindingKind.MissingFunctionPrefix, warning.Kind);
        Assert.Contains($"({stored})", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<mergeCells count=\"1\"><mergeCell ref=\"A2:B2\"/></mergeCells><dataValidations", "Inputs!B2", "inside the merged cells A2:B2")]
    [InlineData("<sheetProtection sheet=\"1\"/><dataValidations", "Inputs!B2", "is protected and Inputs!B2 is locked")]
    public void Run_AListedCellXlsxEditRefusesToEdit_IsRefused(string sheetSetting, string cell, string reason)
    {
        (byte[] original, byte[] edited) = BothWith(sheetSetting);

        WorkbookCellCheckResult result = Check(original, edited, _valueCells);

        CellCheckFinding refusal = Assert.Single(result.Refusals, refusal => refusal.Cell == cell);
        Assert.Equal(CellCheckFindingKind.CellNotEditable, refusal.Kind);
        Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<f t=\"array\" ref=\"D2:D3\">B2:B3*2</f>", "is part of the array formula in Inputs!D2")]
    [InlineData("<f t=\"dataTable\" ref=\"D2:D3\" dt2D=\"0\" dtr=\"0\" r1=\"B2\"/>", "is part of the what-if data table in Inputs!D2")]
    public void Run_AListedCellInsideAnArrayFormulaOrDataTable_IsRefused(string formula, string reason)
    {
        byte[] original = Rewrite(Fixture(ORIGINAL), INPUTS, xml => xml
            .Replace("<v>200</v></c></row>", $"<v>200</v></c><c r=\"D2\">{formula}<v>200</v></c></row>", StringComparison.Ordinal)
            .Replace("<f t=\"shared\" si=\"0\"/><v>80</v></c></row>", "<f t=\"shared\" si=\"0\"/><v>80</v></c><c r=\"D3\"><v>80</v></c></row>", StringComparison.Ordinal));
        byte[] edited = Rewrite(original, INPUTS, xml => xml.Replace("<c r=\"D3\"><v>80</v></c>", "<c r=\"D3\"><v>81</v></c>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(original, edited, ["Inputs!D3"]);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.CellNotEditable, refusal.Kind);
        Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SUM(InputTable[Value])")]
    [InlineData("SUM(InputTable[[#This Row],[Value]])")]
    [InlineData("SUM(InputTable['[Value']])")]
    public void Run_AFormulaThatReadsATableOfTheWorkbook_Passes(string formula)
    {
        byte[] original = WithTable(Fixture(ORIGINAL));
        byte[] edited = Rewrite(WithTable(Fixture(FORMULAS)), INPUTS, xml => xml.Replace(SHARED_FORMULA_EDIT, $"<f>{SecurityElement.Escape(formula)}</f>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(original, edited, _formulaCells);

        Assert.True(result.Passed, Describe(result));
    }

    [Theory]
    [InlineData("stray text", false)]
    [InlineData("<![CDATA[stray]]>", false)]
    [InlineData("<row r=\"9\"/>", true)]
    [InlineData("<!-- note --><?note x?>", true)]
    public void Run_SomethingBetweenTheRows_IsRefusedOnlyWhenItIsText(string between, bool passes)
    {
        byte[] edited = Rewrite(Fixture(VALUES), INPUTS, xml => xml.Replace("</sheetData>", between + "</sheetData>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, _valueCells);

        if (passes)
        {
            Assert.True(result.Passed, Describe(result));
            return;
        }

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.PartChanged, refusal.Kind);
        Assert.Contains("in text between its rows", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_ATableHeaderListed_IsRefused()
    {
        byte[] original = WithTable(Fixture(ORIGINAL));
        byte[] edited = WithTable(Fixture(ORIGINAL));
        edited = Rewrite(edited, INPUTS, xml => xml.Replace("<c r=\"B1\" t=\"s\"><v>1</v></c>", "<c r=\"B1\" t=\"inlineStr\"><is><t>Amount</t></is></c>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(original, edited, ["Inputs!B1"]);

        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.CellNotEditable, refusal.Kind);
        Assert.Contains("is a header of the table InputTable", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<c r=\"B3\" s=\"1\"><v>40</v></c>")]
    [InlineData("<c r=\"B2\" s=\"1\"><v>100</v></c>")]
    public void Run_AnOriginalThatCannotBeRead_IsRefusedAsNoFaultOfInias(string cellHeldTwice)
    {
        byte[] original = Rewrite(Fixture(ORIGINAL), INPUTS, xml => xml.Replace(cellHeldTwice, cellHeldTwice + cellHeldTwice, StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(original, Fixture(VALUES), _valueCells);

        Assert.True(result.OriginalUnreadable);
        CellCheckFinding refusal = Assert.Single(result.Refusals);
        Assert.Equal(CellCheckFindingKind.OriginalUnreadable, refusal.Kind);
        Assert.Equal(INPUTS, refusal.Part);
        Assert.DoesNotContain(AGAIN, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_AnOriginalThatIsNotAPackage_IsRefusedAsNoFaultOfInias()
    {
        WorkbookCellCheckResult result = Check(Encoding.UTF8.GetBytes("Item,Value\n"), Fixture(VALUES), _valueCells);

        Assert.True(result.OriginalUnreadable);
        Assert.DoesNotContain(AGAIN, Assert.Single(result.Refusals).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_AListedCellRewrittenWithTheSameValue_IsNotReportedAsChanged()
    {
        byte[] edited = Rewrite(Fixture(ORIGINAL), INPUTS, xml => xml.Replace("<c r=\"A1\" t=\"s\"><v>0</v></c>", "<c r=\"A1\" t=\"inlineStr\"><is><t>Item</t></is></c>", StringComparison.Ordinal));

        WorkbookCellCheckResult result = Check(edited, ["Inputs!A1"]);

        Assert.True(result.Passed, Describe(result));
        Assert.Empty(result.Cells);
    }

    [Fact]
    public void Run_FromMemory_GivesWhatTheStreamsGive()
    {
        using var original = new MemoryStream(Fixture(ORIGINAL), writable: false);
        using var edited = new MemoryStream(Fixture(VALUES), writable: false);

        WorkbookCellCheckResult fromStreams = WorkbookCellCheck.Run(original, edited, _valueCells);
        WorkbookCellCheckResult fromMemory = WorkbookCellCheck.Run(Fixture(ORIGINAL), Fixture(VALUES), _valueCells);

        Assert.True(fromMemory.Passed, Describe(fromMemory));
        Assert.Equal(fromStreams.Cells, fromMemory.Cells);
        Assert.Equal(fromStreams.MovedResults, fromMemory.MovedResults);
    }

    [Fact]
    public void Run_ALargeSheetWithOneChange_IsReadARowAtATime()
    {
        const int ROWS = 20000;
        var rows = new StringBuilder();
        for (int row = 10; row < 10 + ROWS; row++)
        {
            _ = rows.Append(CultureInfo.InvariantCulture, $"<row r=\"{row}\">");
            foreach (char column in "DEFGHIJKLM")
            {
                _ = rows.Append(CultureInfo.InvariantCulture, $"<c r=\"{column}{row}\"><v>{(row * 7) + column}</v></c>");
            }

            _ = rows.Append("</row>");
        }

        string added = rows.ToString();
        byte[] original = Rewrite(Fixture(ORIGINAL), INPUTS, xml => xml.Replace("</sheetData>", added + "</sheetData>", StringComparison.Ordinal));
        byte[] edited = Rewrite(original, INPUTS, xml => xml.Replace("<c r=\"B2\" s=\"1\"><v>100</v></c>", VALUE_B2, StringComparison.Ordinal));
        long sheetBytes = Entry(original, INPUTS).Length + Entry(edited, INPUTS).Length;

        long before = GC.GetAllocatedBytesForCurrentThread();
        WorkbookCellCheckResult result = WorkbookCellCheck.Run(original, edited, ["Inputs!B2"]);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(result.Passed, Describe(result));
        Assert.Equal([new ChangedCell("Inputs!B2", "100", null, "120", null)], result.Cells);
        Assert.True(allocated < sheetBytes * 40, $"The check allocated {allocated} bytes for {sheetBytes} bytes of sheets.");
    }

    private static WorkbookCellCheckResult Check(byte[] edited, IEnumerable<string> listed)
    {
        return Check(Fixture(ORIGINAL), edited, listed);
    }

    private static WorkbookCellCheckResult Check(byte[] original, byte[] edited, IEnumerable<string> listed)
    {
        using var report = new MemoryStream(original, writable: false);
        using var proposed = new MemoryStream(edited, writable: false);
        return WorkbookCellCheck.Run(report, proposed, listed);
    }

    /// <summary>The original and the values edit, each with the same setting added to the Inputs sheet before its data validations.</summary>
    private static (byte[] Original, byte[] Edited) BothWith(string sheetSetting)
    {
        string Change(string xml)
        {
            return xml.Replace("<dataValidations", sheetSetting, StringComparison.Ordinal);
        }

        return (Rewrite(Fixture(ORIGINAL), INPUTS, Change), Rewrite(Fixture(VALUES), INPUTS, Change));
    }

    private static uint EntryChecksum(byte[] package, string part)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        return zip.GetEntry(part)!.Crc32;
    }

    /// <summary>The package with both the local header and the central directory record of one part declaring the length and CRC given.</summary>
    private static byte[] Declaring(byte[] package, string part, uint length, uint checksum)
    {
        const int LOCAL_SIGNATURE = 0x04034B50;
        const int CENTRAL_SIGNATURE = 0x02014B50;
        byte[] copy = [.. package];
        bool found = false;
        for (int offset = 0; offset < copy.Length - 46; offset++)
        {
            int signature = BinaryPrimitives.ReadInt32LittleEndian(copy.AsSpan(offset));
            (int crc, int size, int nameLength, int name) = signature switch
            {
                LOCAL_SIGNATURE => (14, 22, 26, 30),
                CENTRAL_SIGNATURE => (16, 24, 28, 46),
                _ => (0, 0, 0, 0),
            };
            if (name == 0 || Encoding.UTF8.GetString(copy, offset + name, BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(offset + nameLength))) != part)
            {
                continue;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(offset + crc), checksum);
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(offset + size), length);
            found = true;
        }

        Assert.True(found);
        return copy;
    }

    public enum ArchiveChange
    {
        EncryptedInBothHeaders,
        EncryptedInTheDirectoryOnly,
        LocalNameDiffers,
        DescriptorFlagWithoutDescriptor,
        TrailingBytes,
        ArchiveComment,
        HiddenLocalEntry,
    }

    /// <summary>The package with one part's headers, or the archive around them, changed as a crafted file would change them.</summary>
    private static byte[] Changing(byte[] package, string part, ArchiveChange change)
    {
        const int LOCAL_FLAGS = 6;
        const int LOCAL_CRC = 14;
        const int LOCAL_HEADER_LENGTH = 30;
        const int CENTRAL_FLAGS = 8;
        const int END_RECORD_LENGTH = 22;
        const int END_DIRECTORY_OFFSET = 16;
        const int END_COMMENT_LENGTH = 20;
        const ushort ENCRYPTED = 0x0001;
        const ushort DATA_DESCRIPTOR = 0x0008;
        byte[] copy = [.. package];
        (int local, int central) = Headers(copy, part);
        int end = copy.Length - END_RECORD_LENGTH;
        void SetFlag(int offset, ushort flag)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(offset), (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(offset)) | flag));
        }

        switch (change)
        {
            case ArchiveChange.EncryptedInBothHeaders:
                SetFlag(local + LOCAL_FLAGS, ENCRYPTED);
                SetFlag(central + CENTRAL_FLAGS, ENCRYPTED);
                return copy;
            case ArchiveChange.EncryptedInTheDirectoryOnly:
                SetFlag(central + CENTRAL_FLAGS, ENCRYPTED);
                return copy;
            case ArchiveChange.LocalNameDiffers:
                copy[local + LOCAL_HEADER_LENGTH + part.Length - 1] = (byte)'X';
                return copy;
            case ArchiveChange.DescriptorFlagWithoutDescriptor:
                SetFlag(local + LOCAL_FLAGS, DATA_DESCRIPTOR);
                SetFlag(central + CENTRAL_FLAGS, DATA_DESCRIPTOR);
                copy.AsSpan(local + LOCAL_CRC, 12).Clear();
                return copy;
            case ArchiveChange.TrailingBytes:
                return [.. copy, .. "hidden"u8.ToArray()];
            case ArchiveChange.ArchiveComment:
                BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(end + END_COMMENT_LENGTH), 5);
                return [.. copy, .. "hello"u8.ToArray()];
            case ArchiveChange.HiddenLocalEntry:
                int directory = (int)BinaryPrimitives.ReadUInt32LittleEndian(copy.AsSpan(end + END_DIRECTORY_OFFSET));
                using (var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read))
                {
                    int length = LOCAL_HEADER_LENGTH + part.Length + BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(local + 28))
                        + (int)zip.GetEntry(part)!.CompressedLength;
                    byte[] hidden = copy[local..(local + length)];
                    byte[] result = [.. copy[..directory], .. hidden, .. copy[directory..]];
                    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(result.Length - END_RECORD_LENGTH + END_DIRECTORY_OFFSET), (uint)(directory + length));
                    return result;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(change));
        }
    }

    private static (int Local, int Central) Headers(byte[] package, string part)
    {
        const int LOCAL_SIGNATURE = 0x04034B50;
        const int CENTRAL_SIGNATURE = 0x02014B50;
        int local = -1;
        int central = -1;
        for (int offset = 0; offset < package.Length - 46; offset++)
        {
            int signature = BinaryPrimitives.ReadInt32LittleEndian(package.AsSpan(offset));
            (int nameLength, int name) = signature switch
            {
                LOCAL_SIGNATURE => (26, 30),
                CENTRAL_SIGNATURE => (28, 46),
                _ => (0, 0),
            };
            if (name == 0 || Encoding.UTF8.GetString(package, offset + name, BinaryPrimitives.ReadUInt16LittleEndian(package.AsSpan(offset + nameLength))) != part)
            {
                continue;
            }

            if (signature == LOCAL_SIGNATURE)
            {
                local = offset;
            }
            else
            {
                central = offset;
            }
        }

        Assert.True(local >= 0 && central >= 0);
        return (local, central);
    }

    /// <summary>A stream that cannot seek, so a zip writer puts each entry's checksum and lengths in a data descriptor after its data.</summary>
    private sealed class ForwardOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => inner.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            inner.Flush();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
        }
    }

    /// <summary>The package with a table, InputTable, over Inputs!A1:C3.</summary>
    private static byte[] WithTable(byte[] package)
    {
        const string TABLE_PART = "xl/tables/table1.xml";
        const string TABLE = "<table xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" id=\"1\" name=\"Inputs\" displayName=\"InputTable\" ref=\"A1:C3\"><tableColumns count=\"3\"><tableColumn id=\"1\" name=\"Item\"/><tableColumn id=\"2\" name=\"Value\"/><tableColumn id=\"3\" name=\"Double\"/></tableColumns></table>";
        const string RELATIONSHIP = "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/table\" Target=\"../tables/table1.xml\"/></Relationships>";
        return WithEntry(Rewrite(package, INPUTS_RELATIONSHIPS, xml => xml.Replace("</Relationships>", RELATIONSHIP, StringComparison.Ordinal)),
            TABLE_PART, Encoding.UTF8.GetBytes(TABLE));
    }

    private static string Describe(WorkbookCellCheckResult result)
    {
        return string.Join(Environment.NewLine, result.Refusals.Select(finding => $"{finding.Kind} {finding.Part} {finding.Cell}: {finding.Message}"));
    }

    private static byte[] Fixture(string name)
    {
        return File.ReadAllBytes(Path.Combine("TestResources", "CellCheck", name));
    }

    private static bool Has(byte[] package, string part)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        return zip.GetEntry(part) is not null;
    }

    private static byte[] Entry(byte[] package, string part)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        using var copy = new MemoryStream();
        using (Stream entry = zip.GetEntry(part)!.Open())
        {
            entry.CopyTo(copy);
        }

        return copy.ToArray();
    }

    private static byte[] Rewrite(byte[] package, string part, Func<string, string> change)
    {
        string before = Encoding.UTF8.GetString(Entry(package, part));
        string after = change(before);
        Assert.NotEqual(before, after);
        return WithEntry(package, part, Encoding.UTF8.GetBytes(after));
    }

    private static byte[] WithEntry(byte[] package, string part, byte[] content)
    {
        using var stream = new MemoryStream();
        stream.Write(Without(package, part));
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            using Stream entry = zip.CreateEntry(part).Open();
            entry.Write(content);
        }

        return stream.ToArray();
    }

    private static byte[] Without(byte[] package, string part)
    {
        using var stream = new MemoryStream();
        stream.Write(package);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.GetEntry(part)?.Delete();
        }

        return stream.ToArray();
    }

    /// <summary>The package with the central directory record of one part declaring the size given, as a zip bomb declares its size.</summary>
    private static byte[] DeclaringUnpackedSize(byte[] package, string part, long size)
    {
        const int CENTRAL_RECORD_SIGNATURE = 0x02014B50;
        const int UNCOMPRESSED_SIZE_OFFSET = 24;
        const int NAME_LENGTH_OFFSET = 28;
        const int NAME_OFFSET = 46;
        byte[] copy = [.. package];
        for (int offset = 0; offset < copy.Length - NAME_OFFSET; offset++)
        {
            if (BinaryPrimitives.ReadInt32LittleEndian(copy.AsSpan(offset)) != CENTRAL_RECORD_SIGNATURE)
            {
                continue;
            }

            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(offset + NAME_LENGTH_OFFSET));
            if (Encoding.UTF8.GetString(copy, offset + NAME_OFFSET, nameLength) == part)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(offset + UNCOMPRESSED_SIZE_OFFSET), (uint)size);
                return copy;
            }
        }

        throw new InvalidOperationException($"The package has no central directory record for {part}.");
    }
}
