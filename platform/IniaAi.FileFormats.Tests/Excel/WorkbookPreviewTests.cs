using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using IniaAi.FileFormats.Excel.CellCheck;
using IniaAi.FileFormats.Excel.Preview;

namespace IniaAi.FileFormats.Tests.Excel;

/// <summary>
/// The picture of the sheets around the cells that differ between two copies of a workbook: which cells are marked and
/// how, the window of rows and columns it shows, what it counts instead, and the sheet's own look.
/// </summary>
public class WorkbookPreviewTests
{
    private const string PERCENT = "0%";
    private const string FIRST_SHEET = "xl/worksheets/sheet1.xml";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public void AnEditedInput_AndTheResultsItMoves_AreMarkedApart_AsTheirCellsShowThem()
    {
        PreviewSheet sheet = Sheet(Growth(0.02), Growth(0.1), "Inputs");

        Assert.Equal((1, 2), (sheet.Edited, sheet.Moved));
        Assert.Equal(
            new PreviewCell(2) { Shown = "10%", IsNumber = true, Style = null, Mark = PreviewMark.Edited, WasShown = "2%" },
            Cell(sheet, "B2"));
        PreviewCell revenue = Cell(sheet, "C1");
        Assert.Equal(("1,100", "1,020", PreviewMark.Moved, "B1*(1+B2)", null), (revenue.Shown, revenue.WasShown, revenue.Mark, revenue.Formula, revenue.WasFormula));
        Assert.Equal(("Revenue", null, null, false), (Cell(sheet, "A1").Shown, Cell(sheet, "A1").Mark, Cell(sheet, "A1").WasShown, Cell(sheet, "A1").IsNumber));
    }

    [Fact]
    public void AFormulaReplacedByANumber_AFilledCell_AndAClearedOne_AreEdits()
    {
        byte[] before = Book(static book =>
        {
            IXLWorksheet sheet = book.AddWorksheet("Inputs");
            sheet.Cell("A1").Value = 4;
            sheet.Cell("B1").FormulaA1 = "A1*2";
            sheet.Cell("C1").Value = "Draft";
        });
        byte[] after = Book(static book =>
        {
            IXLWorksheet sheet = book.AddWorksheet("Inputs");
            sheet.Cell("A1").Value = 4;
            sheet.Cell("B1").Value = 8;
            sheet.Cell("D1").Value = 5;
        });

        PreviewSheet sheet = Sheet(before, after, "Inputs");

        Assert.Equal((3, 0), (sheet.Edited, sheet.Moved));
        Assert.Equal(("8", "8", null, "A1*2"), (Cell(sheet, "B1").Shown, Cell(sheet, "B1").WasShown, Cell(sheet, "B1").Formula, Cell(sheet, "B1").WasFormula));
        Assert.Equal((null, "Draft", PreviewMark.Edited), (Cell(sheet, "C1").Shown, Cell(sheet, "C1").WasShown, Cell(sheet, "C1").Mark));
        Assert.Equal(("5", null, PreviewMark.Edited), (Cell(sheet, "D1").Shown, Cell(sheet, "D1").WasShown, Cell(sheet, "D1").Mark));
    }

    [Fact]
    public void ACellThatTakesOverASharedFormula_IsNotAnEdit_AndItsFormulaIsWrittenForItsOwnCell()
    {
        byte[] before = WithRows("<row r=\"1\"><c r=\"A1\"><v>1</v></c><c r=\"B1\"><f t=\"shared\" ref=\"B1:B3\" si=\"0\">A1*2</f><v>2</v></c></row>"
            + "<row r=\"2\"><c r=\"A2\"><v>2</v></c><c r=\"B2\"><f t=\"shared\" si=\"0\"/><v>4</v></c></row>"
            + "<row r=\"3\"><c r=\"A3\"><v>3</v></c><c r=\"B3\"><f t=\"shared\" si=\"0\"/><v>6</v></c></row>");
        byte[] after = WithRows("<row r=\"1\"><c r=\"A1\"><v>1</v></c><c r=\"B1\"><v>9</v></c></row>"
            + "<row r=\"2\"><c r=\"A2\"><v>2</v></c><c r=\"B2\"><f t=\"shared\" ref=\"B2:B3\" si=\"0\">A2*2</f><v>4</v></c></row>"
            + "<row r=\"3\"><c r=\"A3\"><v>3</v></c><c r=\"B3\"><f t=\"shared\" si=\"0\"/><v>6</v></c></row>");

        PreviewSheet sheet = Sheet(before, after, "Inputs");

        Assert.Equal((1, 0), (sheet.Edited, sheet.Moved));
        Assert.Equal("A1*2", Cell(sheet, "B1").WasFormula);
        Assert.Equal(("A3*2", null), (Cell(sheet, "B3").Formula, Cell(sheet, "B3").Mark));
    }

    [Fact]
    public void ACellAnArrayFormulaFills_Moves_AndAResultThatDiffersOnlyInItsLastDigitsDoesNot()
    {
        static string Rows(string first, string second, string rounded)
        {
            return $"<row r=\"1\"><c r=\"A1\"><f t=\"array\" ref=\"A1:A2\">C1:C2*2</f><v>{first}</v></c><c r=\"B1\"><f>1/3</f><v>{rounded}</v></c></row><row r=\"2\"><c r=\"A2\"><v>{second}</v></c></row>";
        }

        PreviewSheet sheet = Sheet(WithRows(Rows("2", "4", "0.33333333333333331")), WithRows(Rows("6", "8", "0.33333333333333337")), "Inputs");

        Assert.Equal((0, 2), (sheet.Edited, sheet.Moved));
        Assert.Equal((PreviewMark.Moved, "4"), (Cell(sheet, "A2").Mark, Cell(sheet, "A2").WasShown));
    }

    [Fact]
    public void AResultTheEarlierCopyDoesNotStore_IsMarkedOnlyWhenItIsKnownToHaveMoved()
    {
        byte[] before = WithRows("<row r=\"1\"><c r=\"A1\"><v>1</v></c><c r=\"B1\"><f>A1*2</f></c><c r=\"C1\"><f>A1*3</f></c></row>");
        byte[] after = WithRows("<row r=\"1\"><c r=\"A1\"><v>2</v></c><c r=\"B1\"><f>A1*2</f><v>4</v></c><c r=\"C1\"><f>A1*3</f><v>6</v></c></row>");
        var focus = new PreviewFocus([], new Dictionary<string, string?> { ["Inputs!B1"] = "2.0x" });

        PreviewSheet sheet = Sheet(before, after, "Inputs", focus);

        Assert.Equal((1, 1, 1), (sheet.Edited, sheet.Moved, sheet.Unknown));
        Assert.Equal((PreviewMark.Moved, "2.0x"), (Cell(sheet, "B1").Mark, Cell(sheet, "B1").WasShown));
        Assert.Null(Cell(sheet, "C1").Mark);
        Assert.Equal((1, 1, 0), Count(Sheet(before, after, "Inputs", focus with { ListsEveryMove = true })));
    }

    [Fact]
    public void AResultTheChangeDidNotMove_IsNotMarked_WhenEveryMoveIsKnown()
    {
        static byte[] Book(string input, string doubled, string today, string since)
        {
            return WithRows($"<row r=\"1\"><c r=\"A1\"><v>{input}</v></c><c r=\"B1\"><f>TODAY()</f><v>{today}</v></c><c r=\"C1\"><f>B1-46000</f><v>{since}</v></c><c r=\"D1\"><f>A1*2</f><v>{doubled}</v></c></row>");
        }

        byte[] before = Book("1", "2", "46000", "0");
        byte[] after = Book("2", "4", "46010", "10");
        var focus = new PreviewFocus([], new Dictionary<string, string?> { ["Inputs!D1"] = "2" });

        Assert.Equal((1, 3, 0), Count(Sheet(before, after, "Inputs", focus)));
        PreviewSheet sheet = Sheet(before, after, "Inputs", focus with { ListsEveryMove = true });
        Assert.Equal((1, 1, 0), Count(sheet));
        Assert.Equal(("10", null, null), (Cell(sheet, "C1").Shown, Cell(sheet, "C1").Mark, Cell(sheet, "C1").WasShown));
    }

    [Fact]
    public void AValueBefore_IsTheOneTheCheckLists_ThoughTheEarlierFileStoresAnOldResult()
    {
        static byte[] Book(string input, string result)
        {
            return WithRows($"<row r=\"1\"><c r=\"A1\"><v>{input}</v></c><c r=\"B1\"><f>A1*2</f><v>{result}</v></c></row>");
        }

        PreviewSheet sheet = Sheet(Book("1", "4"), Book("2", "4"), "Inputs", new PreviewFocus([], new Dictionary<string, string?> { ["Inputs!B1"] = "2" }, ListsEveryMove: true));

        Assert.Equal((PreviewMark.Moved, "2", "4"), (Cell(sheet, "B1").Mark, Cell(sheet, "B1").WasShown, Cell(sheet, "B1").Shown));
    }

    [Fact]
    public void ATypedNumber_ThatDiffersInItsLastDigits_IsAnEdit()
    {
        PreviewSheet sheet = Sheet(
            WithRows("<row r=\"1\"><c r=\"A1\"><v>1000000000</v></c><c r=\"B1\"><v>0.1</v></c></row>"),
            WithRows("<row r=\"1\"><c r=\"A1\"><v>1000000000.5</v></c><c r=\"B1\"><v>1E-1</v></c></row>"),
            "Inputs");

        Assert.Equal((1, 0, 0), Count(sheet));
        Assert.Equal(PreviewMark.Edited, Cell(sheet, "A1").Mark);
    }

    [Fact]
    public void ALaterCellOfASharedFormula_OverWholeColumns_HasItsOwnFormula()
    {
        static byte[] Book(string total)
        {
            return WithRows($"<row r=\"1\"><c r=\"A1\"><v>{total}</v></c><c r=\"C1\"><f t=\"shared\" ref=\"C1:D1\" si=\"0\">SUM(A:A)+SUM($A:$A)+SUM(3:$3)</f><v>{total}</v></c><c r=\"D1\"><f t=\"shared\" si=\"0\"/><v>7</v></c></row>"
                + "<row r=\"2\"><c r=\"C2\"><f t=\"shared\" ref=\"C2:C3\" si=\"1\">SUM(5:5)</f><v>0</v></c></row><row r=\"3\"><c r=\"C3\"><f t=\"shared\" si=\"1\"/><v>0</v></c></row>");
        }

        PreviewSheet sheet = Sheet(Book("1"), Book("2"), "Inputs");

        Assert.Equal("SUM(B:B)+SUM($A:$A)+SUM(3:$3)", Cell(sheet, "D1").Formula);
        Assert.Equal("SUM(6:6)", Cell(sheet, "C3").Formula);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HiddenLinesThatChanged_TakeNoMoreThanTheWindowHolds(bool areRows)
    {
        int visible = areRows ? WorkbookPreviewReader.MAX_ROWS : WorkbookPreviewReader.MAX_COLUMNS;
        string Lines(int raised)
        {
            IEnumerable<int> all = Enumerable.Range(1, visible + 100);
            return areRows
                ? string.Concat(all.Select(row => $"<row r=\"{row}\"{(row > visible ? " hidden=\"1\"" : string.Empty)}><c r=\"A{row}\"><v>{(row > visible ? row + raised : row)}</v></c></row>"))
                : $"<row r=\"1\">{string.Concat(all.Select(column => $"<c r=\"{new CellPosition(column, 1).Name}\"><v>{(column > visible ? column + raised : column)}</v></c>"))}</row>";
        }

        string settings = areRows ? string.Empty : $"<cols><col min=\"{visible + 1}\" max=\"{visible + 100}\" width=\"9\" hidden=\"1\"/></cols>";

        PreviewSheet sheet = Sheet(WithRows(Lines(0), settings), WithRows(Lines(1), settings), "Inputs");

        Assert.Equal(100, sheet.Edited);
        Assert.Equal(visible, areRows ? sheet.Rows.Count : sheet.Columns.Count);
        IReadOnlyList<PreviewGap> gaps = areRows ? sheet.RowGaps : sheet.ColumnGaps;
        Assert.Equal(100 - (areRows ? sheet.Rows.Count(static row => row.Hidden) : sheet.Columns.Count(static column => column.Hidden)), gaps.Sum(static gap => gap.Edited));
    }

    [Fact]
    public void ASheetOfLongTexts_StopsAtTheSizeLimit_AndCountsTheRowsLeftOut()
    {
        const int ROWS = 12;
        const int COLUMNS = 30;
        static byte[] Book(char letter)
        {
            string text = new(letter, WorkbookPreviewReader.MAX_TEXT - 10);
            return WithRows(string.Concat(Enumerable.Range(1, ROWS).Select(row =>
                $"<row r=\"{row}\">{string.Concat(Enumerable.Range(1, COLUMNS).Select(column => $"<c r=\"{new CellPosition(column, row).Name}\" t=\"str\"><f>\"{text}\"</f><v>{text}</v></c>"))}</row>")));
        }

        PreviewSheet sheet = Sheet(Book('a'), Book('b'), "Inputs");

        int characters = sheet.Rows.Sum(static row => row.Cells.Sum(static cell => cell.Shown!.Length + cell.Formula!.Length + cell.WasShown!.Length + cell.WasFormula!.Length));
        Assert.InRange(characters, 800_000, 1_000_000);
        Assert.Equal(new PreviewGap(sheet.Rows.Count + 1, ROWS, (ROWS - sheet.Rows.Count) * COLUMNS, 0, false), Assert.Single(sheet.RowGaps));
    }

    [Fact]
    public void ALongSheet_KeepsItsHeadings_TheEdit_AndTheWantedResult_AndCountsTheRowsLeftOut()
    {
        static byte[] Long(double growth)
        {
            return Book(book =>
            {
                IXLWorksheet sheet = book.AddWorksheet("Inputs");
                sheet.Cell("A1").Value = "Line";
                sheet.Cell("B1").Value = "FY2027";
                for (int row = 2; row <= 3000; row++)
                {
                    sheet.Cell(row, 1).Value = $"Line {row}";
                    if (row == 1500)
                    {
                        sheet.Cell(row, 2).Value = growth;
                    }
                    else
                    {
                        sheet.Cell(row, 2).FormulaA1 = $"$B$1500*{row}";
                    }
                }
            });
        }

        PreviewSheet sheet = Sheet(Long(1), Long(2), "Inputs", new PreviewFocus(["Inputs!B2900"], new Dictionary<string, string?>()));

        Assert.Equal((1, 2998), (sheet.Edited, sheet.Moved));
        Assert.Equal(WorkbookPreviewReader.MAX_ROWS, sheet.Rows.Count);
        List<int> rows = [.. sheet.Rows.Select(static row => row.Index)];
        Assert.Equal([1, 2, 3, 4, 5], rows.Take(5));
        Assert.Contains(1500, rows);
        Assert.Contains(1510, rows);
        Assert.Contains(2900, rows);
        Assert.Equal([(6, false), (2919, false)], sheet.RowGaps.Where((_, at) => at != 1).Select(static gap => (gap.First, gap.Hidden)));
        Assert.Equal(sheet.Moved, sheet.RowGaps.Sum(static gap => gap.Moved) + sheet.Rows.Sum(static row => row.Cells.Count(static cell => cell.Mark == PreviewMark.Moved)));
        Assert.Equal(0, sheet.RowGaps.Sum(static gap => gap.Edited));
    }

    [Fact]
    public void AWideSheet_KeepsItsLabelColumns_AndTheColumnsAroundTheEdit()
    {
        static byte[] Wide(double value)
        {
            return Book(book =>
            {
                IXLWorksheet sheet = book.AddWorksheet("Inputs");
                sheet.Cell("A1").Value = "Revenue";
                for (int column = 2; column <= 200; column++)
                {
                    sheet.Cell(1, column).Value = column == 100 ? value : column;
                }
            });
        }

        PreviewSheet sheet = Sheet(Wide(1), Wide(2), "Inputs");

        Assert.Equal(WorkbookPreviewReader.MAX_COLUMNS, sheet.Columns.Count);
        Assert.Equal([1, 2, 87], sheet.Columns.Take(3).Select(static column => column.Index));
        Assert.Equal([new PreviewGap(3, 86, 0, 0, false), new PreviewGap(115, 200, 0, 0, false)], sheet.ColumnGaps);
    }

    [Fact]
    public void HiddenRowsColumnsAndSheets_AreLeftOutOrMarked_NeverShownAsPlainOnes()
    {
        static byte[] Hidden(double value)
        {
            return Book(book =>
            {
                IXLWorksheet inputs = book.AddWorksheet("Inputs");
                IXLWorksheet notes = book.AddWorksheet("Notes");
                foreach (IXLWorksheet sheet in (IXLWorksheet[])[inputs, notes])
                {
                    for (int row = 1; row <= 6; row++)
                    {
                        sheet.Cell(row, 1).Value = row;
                        sheet.Cell(row, 3).FormulaA1 = $"Inputs!$A$5*{row}";
                    }
                }

                inputs.Cell("A5").Value = value;
                inputs.Rows(2, 3).Hide();
                inputs.Row(5).Hide();
                inputs.Column(2).Hide();
                notes.Hide();
            });
        }

        WorkbookPreview preview = Read(Hidden(1), Hidden(2));

        PreviewSheet inputs = preview.Sheets[0];
        Assert.Equal([(1, false), (4, false), (5, true), (6, false)], inputs.Rows.Select(static row => (row.Index, row.Hidden)));
        Assert.Equal([new PreviewGap(2, 3, 0, 2, true)], inputs.RowGaps);
        Assert.Equal([new PreviewGap(2, 2, 0, 0, true)], inputs.ColumnGaps);
        Assert.Equal(("Notes", true, 0, 6), (preview.Sheets[1].Name, preview.Sheets[1].Hidden, preview.Sheets[1].Edited, preview.Sheets[1].Moved));
    }

    [Fact]
    public void TheSheetsOwnLook_IsKept_AndAWhiteFillIsNone()
    {
        static byte[] Styled(double value)
        {
            return Book(book =>
            {
                IXLWorksheet sheet = book.AddWorksheet("Inputs");
                sheet.RightToLeft = true;
                sheet.SheetView.Freeze(2, 1);
                sheet.Column(1).Width = 32;
                sheet.Range("A1:C1").Merge();
                IXLCell title = sheet.Cell("A1");
                title.Value = "Base case";
                title.Style.Font.Bold = true;
                title.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F3864");
                title.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                sheet.Cell("A2").Value = "A note that wraps";
                sheet.Cell("A2").Style.Alignment.WrapText = true;
                sheet.Cell("A2").Style.Fill.BackgroundColor = XLColor.White;
                sheet.Cell("C2").Value = "FY2027";
                sheet.Cell("B2").Style.Fill.BackgroundColor = XLColor.FromTheme(XLThemeColor.Text1, 0.5);
                sheet.Cell("A3").Value = value;
                sheet.Cell("A3").Style.Border.TopBorder = XLBorderStyleValues.Thin;
            });
        }

        WorkbookPreview preview = Read(Styled(1), Styled(2));

        PreviewSheet sheet = Assert.Single(preview.Sheets);
        Assert.Equal((true, 2, 1), (sheet.RightToLeft, sheet.FrozenRows, sheet.FrozenColumns));
        Assert.Equal(32, sheet.Columns[0].Width, 1.0);
        Assert.Equal(["A1:C1"], sheet.Merges);
        Assert.Equal(new PreviewStyle(true, "#1F3864", "center", false, 0, false, false), Look("A1"));
        Assert.Equal(new PreviewStyle(false, null, null, true, 0, false, false), Look("A2"));
        Assert.Equal("#808080", Look("B2").Fill);
        Assert.True(Look("A3").LineAbove);

        PreviewStyle Look(string cell)
        {
            return preview.Styles[Cell(sheet, cell).Style!.Value];
        }
    }

    [Fact]
    public void EverySheetIsListed_InTheWorkbooksOrder_AndOnlyTheFirstOnesThatChangedHaveRows()
    {
        static byte[] Many(double value)
        {
            return Book(book =>
            {
                _ = book.AddWorksheet("Cover").Cell("A1").Value = "Cover";
                for (int number = 1; number <= WorkbookPreviewReader.MAX_SHEETS + 2; number++)
                {
                    IXLWorksheet sheet = book.AddWorksheet($"Year {number}");
                    if (number == 12)
                    {
                        sheet.Cell("A1").Value = value;
                    }
                    else
                    {
                        sheet.Cell("A1").FormulaA1 = "'Year 12'!A1*2";
                    }
                }
            });
        }

        WorkbookPreview preview = Read(Many(1), Many(2));

        Assert.Equal(["Cover", "Year 1", "Year 2"], preview.Sheets.Take(3).Select(static sheet => sheet.Name));
        Assert.Equal((0, 0, 0), (preview.Sheets[0].Edited, preview.Sheets[0].Moved, preview.Sheets[0].Rows.Count));
        Assert.Equal(WorkbookPreviewReader.MAX_SHEETS, preview.Sheets.Count(static sheet => sheet.Rows.Count > 0));
        Assert.NotEmpty(preview.Sheets.Single(static sheet => sheet.Edited == 1).Rows);
        Assert.Equal(11, preview.Sheets.Sum(static sheet => sheet.Moved));
    }

    [Fact]
    public void ASheetWhereNothingDiffers_HasRows_WhenACellOnItIsWanted()
    {
        static byte[] Two(double value)
        {
            return Book(book =>
            {
                book.AddWorksheet("Inputs").Cell("A1").Value = value;
                book.AddWorksheet("Checks").Cell("B2").Value = 7;
            });
        }

        PreviewSheet sheet = Sheet(Two(1), Two(2), "Checks", new PreviewFocus(["checks!B2"], new Dictionary<string, string?>()));

        Assert.Equal((0, 0), (sheet.Edited, sheet.Moved));
        Assert.Equal(("7", null), (Cell(sheet, "B2").Shown, Cell(sheet, "B2").Mark));
    }

    [Fact]
    public void AVeryLongText_IsCut()
    {
        static byte[] Text(string text)
        {
            return Book(book => book.AddWorksheet("Inputs").Cell("A1").Value = text);
        }

        PreviewCell cell = Cell(Sheet(Text("Short"), Text(new string('a', 5000)), "Inputs"), "A1");

        Assert.Equal(WorkbookPreviewReader.MAX_TEXT + 1, cell.Shown!.Length);
    }

    [Fact]
    public void AFileThatIsNoWorkbook_GivesNoPreview()
    {
        byte[] workbook = Growth(0.02);

        Assert.Null(WorkbookPreviewReader.Read(workbook, "not a workbook"u8.ToArray(), PreviewFocus.None, _ct));
        Assert.Null(WorkbookPreviewReader.Read(workbook, workbook[..^20], PreviewFocus.None, _ct));
    }

    private static byte[] Growth(double growth)
    {
        return Book(book =>
        {
            IXLWorksheet sheet = book.AddWorksheet("Inputs");
            sheet.Cell("A1").Value = "Revenue";
            sheet.Cell("B1").Value = 1000;
            sheet.Cell("C1").FormulaA1 = "B1*(1+B2)";
            sheet.Cell("C1").Style.NumberFormat.Format = "#,##0";
            sheet.Cell("D1").FormulaA1 = "C1/1000";
            sheet.Cell("A2").Value = "Revenue growth";
            sheet.Cell("B2").Value = growth;
            sheet.Cell("B2").Style.NumberFormat.Format = PERCENT;
        });
    }

    private WorkbookPreview Read(byte[] before, byte[] after, PreviewFocus? focus = null)
    {
        WorkbookPreview? preview = WorkbookPreviewReader.Read(before, after, focus ?? PreviewFocus.None, _ct);
        Assert.NotNull(preview);
        return preview;
    }

    private PreviewSheet Sheet(byte[] before, byte[] after, string name, PreviewFocus? focus = null)
    {
        return Read(before, after, focus).Sheets.Single(sheet => sheet.Name == name);
    }

    private static (int Edited, int Moved, int Unknown) Count(PreviewSheet sheet)
    {
        return (sheet.Edited, sheet.Moved, sheet.Unknown);
    }

    private static PreviewCell Cell(PreviewSheet sheet, string address)
    {
        int column = address[0] - 'A' + 1;
        int row = int.Parse(address[1..], System.Globalization.CultureInfo.InvariantCulture);
        return sheet.Rows.Single(candidate => candidate.Index == row).Cells.Single(candidate => candidate.Column == column);
    }

    private static byte[] Book(Action<XLWorkbook> build)
    {
        using var book = new XLWorkbook();
        build(book);
        using var stream = new MemoryStream();
        book.SaveAs(stream, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        return stream.ToArray();
    }

    /// <summary>The cell check's workbook with the rows of its first sheet replaced, for what the workbook library does not write.</summary>
    private static byte[] WithRows(string rows, string settings = "")
    {
        using var stream = new MemoryStream();
        stream.Write(File.ReadAllBytes(Path.Combine("TestResources", "CellCheck", "original.xlsm")));
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.GetEntry(FIRST_SHEET)!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(FIRST_SHEET).Open(), new UTF8Encoding(false));
            writer.Write($"<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">{settings}<sheetData>{rows}</sheetData></worksheet>");
        }

        return stream.ToArray();
    }
}
