using System.IO.Compression;
using System.Text;
using IniaAi.FileFormats.ContractTests;
using IniaAi.FileFormats.Excel;

namespace IniaAi.FileFormats.Tests.Excel;

/// <summary>
/// Setting a workbook to recalculate when Excel opens it, on the cell check's synthetic macro
/// workbook: only the calculation settings change, the macro project and every other part keep
/// their bytes and order, and a workbook that already recalculates, cannot be read or is Strict
/// Open XML is returned as it came, over the same array.
/// </summary>
public class WorkbookCalculationTests
{
    private const string WORKBOOK_PART = "xl/workbook.xml";
    private const string MACROS_PART = "xl/vbaProject.bin";
    private const string ORIGINAL_CALC = "<calcPr calcId=\"191029\"/>";
    private const string TRANSITIONAL = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string STRICT = "http://purl.oclc.org/ooxml/spreadsheetml/main";

    [Fact]
    public void AWorkbookWithCalculationSettings_GetsFullCalculationOnLoad_AndKeepsItsCalcId()
    {
        byte[] workbook = Fixture();

        byte[] recalculating = Recalculating(workbook);

        Assert.Contains("<calcPr calcId=\"191029\" fullCalcOnLoad=\"1\" />", Part(recalculating, WORKBOOK_PART), StringComparison.Ordinal);
    }

    [Fact]
    public void AWorkbookWithoutCalculationSettings_GetsThemAfterItsDefinedNames()
    {
        byte[] workbook = WithWorkbookPart(Fixture(), xml => xml.Replace(ORIGINAL_CALC, string.Empty, StringComparison.Ordinal));

        string part = Part(Recalculating(workbook), WORKBOOK_PART);

        Assert.Contains("</definedNames><calcPr fullCalcOnLoad=\"1\" /></workbook>", part, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryOtherPart_KeepsItsBytesAndItsOrder_TheMacroProjectIncluded()
    {
        byte[] workbook = Fixture();

        byte[] recalculating = Recalculating(workbook);

        Assert.Equal(Entries(workbook).Select(static entry => entry.Name), Entries(recalculating).Select(static entry => entry.Name));
        foreach ((string name, byte[] bytes) in Entries(workbook).Where(static entry => entry.Name != WORKBOOK_PART))
        {
            Assert.Equal(bytes, Entries(recalculating).Single(entry => entry.Name == name).Bytes);
        }

        Assert.NotEmpty(Entries(recalculating).Single(static entry => entry.Name == MACROS_PART).Bytes);
    }

    [Fact]
    public void AWorkbookThatAlreadyRecalculatesOnLoad_ComesBackAsTheSameArray()
    {
        byte[] recalculating = Recalculating(Fixture());

        AssertUnchanged(recalculating);
    }

    [Fact]
    public void AStrictOpenXmlWorkbook_ComesBackUnchanged()
    {
        byte[] strict = WithWorkbookPart(Fixture(), xml => xml.Replace(TRANSITIONAL, STRICT, StringComparison.Ordinal));
        Assert.Contains(STRICT, Part(strict, WORKBOOK_PART), StringComparison.Ordinal);

        AssertUnchanged(strict);
    }

    [Fact]
    public void AFileThatIsNotAWorkbook_OrAWorkbookPartWithADtd_ComesBackUnchanged()
    {
        byte[] notAPackage = Encoding.UTF8.GetBytes("not a workbook");
        byte[] declaring = EntityPackages.NamingAnExternalDtd(Fixture(), WORKBOOK_PART, new Uri("http://127.0.0.1:9/never.dtd"));

        AssertUnchanged(notAPackage);
        AssertUnchanged(declaring);
    }

    private static byte[] Recalculating(byte[] workbook)
    {
        using MemoryStream stream = WorkbookCalculation.WithFullCalculationOnLoad(workbook);
        Assert.Equal(0, stream.Position);
        return stream.ToArray();
    }

    private static void AssertUnchanged(byte[] workbook)
    {
        using MemoryStream stream = WorkbookCalculation.WithFullCalculationOnLoad(workbook);
        Assert.True(stream.TryGetBuffer(out ArraySegment<byte> buffer));
        Assert.Same(workbook, buffer.Array);
        Assert.False(stream.CanWrite);
    }

    private static byte[] Fixture()
    {
        return File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestResources", "CellCheck", "original.xlsm"));
    }

    private static string Part(byte[] workbook, string name)
    {
        return Encoding.UTF8.GetString(Entries(workbook).Single(entry => entry.Name == name).Bytes);
    }

    private static List<(string Name, byte[] Bytes)> Entries(byte[] workbook)
    {
        using var archive = new ZipArchive(new MemoryStream(workbook), ZipArchiveMode.Read);
        var entries = new List<(string Name, byte[] Bytes)>();
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            using Stream read = entry.Open();
            using var bytes = new MemoryStream();
            read.CopyTo(bytes);
            entries.Add((entry.FullName, bytes.ToArray()));
        }

        return entries;
    }

    private static byte[] WithWorkbookPart(byte[] workbook, Func<string, string> change)
    {
        using var target = new MemoryStream();
        using (var rewritten = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] bytes) in Entries(workbook))
            {
                using Stream write = rewritten.CreateEntry(name).Open();
                write.Write(name == WORKBOOK_PART ? Encoding.UTF8.GetBytes(change(Encoding.UTF8.GetString(bytes))) : bytes);
            }
        }

        return target.ToArray();
    }
}
