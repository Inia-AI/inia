using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace IniaAi.FileFormats.Excel;

/// <summary>The calculation settings of a workbook package, changed at the level of its zip entries.</summary>
public static class WorkbookCalculation
{
    private const string WORKBOOK_PART = "xl/workbook.xml";
    private const string CALC_PROPERTIES = "calcPr";
    private const string FULL_CALC_ON_LOAD = "fullCalcOnLoad";
    private const string TRUE_VALUE = "1";
    private const string WORKBOOK_ELEMENT = "workbook";

    /// <summary>Room beyond the original's size for the rewritten package, so its stream does not grow by copying.</summary>
    private const int REWRITE_HEADROOM = 64 * 1024;

    private static readonly XNamespace _spreadsheetMl = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>The elements a workbook part holds before <c>calcPr</c>, in the schema's order.</summary>
    private static readonly HashSet<string> _beforeCalcProperties =
    [
        "fileVersion", "fileSharing", "workbookPr", "workbookProtection", "bookViews", "sheets",
        "functionGroups", "externalReferences", "definedNames",
    ];

    private static readonly HashSet<string> _trueValues = new(StringComparer.OrdinalIgnoreCase) { TRUE_VALUE, "true" };

    /// <summary>
    /// The workbook with <c>fullCalcOnLoad</c> set in its calculation settings, so Excel
    /// recalculates every formula when it opens the file and shows no stored result that an edit
    /// left stale. Only the workbook part changes: every other entry, a macro project
    /// (<c>xl/vbaProject.bin</c>), the charts and the drawings included, keeps its exact bytes and
    /// its order. The answer is a stream at its start, for the caller to store without copying it
    /// to an array. A workbook that already sets it, a package with no workbook part, one that
    /// cannot be read or declares a DTD, and a Strict Open XML workbook come back unchanged, as a
    /// read-only stream over the same array; a rewritten workbook comes back in a new stream.
    /// </summary>
    public static MemoryStream WithFullCalculationOnLoad(byte[] workbook)
    {
        XDocument? part;
        try
        {
            part = ReadWorkbookPart(workbook);
        }
        catch (Exception exception) when (exception is InvalidDataException or XmlException)
        {
            return Unchanged(workbook);
        }

        if (part?.Root is not { } root || root.Name != _spreadsheetMl + WORKBOOK_ELEMENT)
        {
            return Unchanged(workbook);
        }

        XElement? calc = root.Element(_spreadsheetMl + CALC_PROPERTIES);
        if (calc is not null && _trueValues.Contains((string?)calc.Attribute(FULL_CALC_ON_LOAD) ?? string.Empty))
        {
            return Unchanged(workbook);
        }

        if (calc is null)
        {
            calc = new XElement(_spreadsheetMl + CALC_PROPERTIES);
            XElement? last = root.Elements().LastOrDefault(element => element.Name.Namespace == _spreadsheetMl && _beforeCalcProperties.Contains(element.Name.LocalName));
            if (last is null)
            {
                root.AddFirst(calc);
            }
            else
            {
                last.AddAfterSelf(calc);
            }
        }

        calc.SetAttributeValue(FULL_CALC_ON_LOAD, TRUE_VALUE);
        return Rewrite(workbook, part);
    }

    private static MemoryStream Unchanged(byte[] workbook)
    {
        return new MemoryStream(workbook, 0, workbook.Length, writable: false, publiclyVisible: true);
    }

    private static XDocument? ReadWorkbookPart(byte[] workbook)
    {
        using var archive = new ZipArchive(new MemoryStream(workbook, writable: false), ZipArchiveMode.Read);
        ZipArchiveEntry? entry = archive.GetEntry(WORKBOOK_PART);
        if (entry is null)
        {
            return null;
        }

        using Stream stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static MemoryStream Rewrite(byte[] workbook, XDocument part)
    {
        using var source = new ZipArchive(new MemoryStream(workbook, writable: false), ZipArchiveMode.Read);
        var target = new MemoryStream(workbook.Length + REWRITE_HEADROOM);
        using (var rewritten = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (ZipArchiveEntry entry in source.Entries)
            {
                ZipArchiveEntry copy = rewritten.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                copy.LastWriteTime = entry.LastWriteTime;
                using Stream write = copy.Open();
                if (entry.FullName == WORKBOOK_PART)
                {
                    using var writer = XmlWriter.Create(write, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false });
                    part.Save(writer);
                }
                else
                {
                    using Stream read = entry.Open();
                    read.CopyTo(write);
                }
            }
        }

        target.Position = 0;
        return target;
    }
}
