using System.Xml.Linq;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>
/// The cell check: accepts a workbook Inia edited only when the cells Inia listed are the only change. It allows
/// exactly what <c>xlsx-edit</c> and <c>xlsx-recalc --write-back</c> change (agent-runtime ADRs 0169 and 0170): a
/// listed cell's value and plain formula, any other formula cell's stored result, a dimension and row spans widened
/// for a new cell, <c>calcPr</c> in the workbook part, the calculation chain removed with its relationship and content
/// type, and the next cell of a shared formula group taking the group's formula. Every other part keeps its bytes, and
/// no changed formula reaches outside the workbook, through a defined name included. The check never throws on what
/// it reads: a file it cannot read is a refusal.
/// </summary>
public static class WorkbookCellCheck
{
    private const string CALC_PROPERTIES = "calcPr";
    private const string DEFINED_NAMES = "definedNames";
    private const string FULL_CALC_ON_LOAD = "fullCalcOnLoad";
    private const string CALC_CHAIN_TARGET = "calcChain.xml";
    private const string PART_NAME_ATTRIBUTE = "PartName";
    private const string OVERRIDE = "Override";

    private static readonly string[] _trueValues = ["1", "true"];

    /// <param name="original">The workbook as the report holds it.</param>
    /// <param name="edited">The workbook Inia proposes.</param>
    /// <param name="listedCells">The cells Inia says it changed, each as <c>Sheet1!B4</c> or <c>'Sheet name'!B4</c>.</param>
    public static WorkbookCellCheckResult Run(Stream original, Stream edited, IEnumerable<string> listedCells)
    {
        return Check(() => (CellCheckPackage.Bytes(original), CellCheckPackage.Bytes(edited)), listedCells);
    }

    /// <inheritdoc cref="Run(Stream, Stream, IEnumerable{string})"/>
    public static WorkbookCellCheckResult Run(ReadOnlyMemory<byte> original, ReadOnlyMemory<byte> edited, IEnumerable<string> listedCells)
    {
        return Check(() => (CellCheckPackage.Bytes(original), CellCheckPackage.Bytes(edited)), listedCells);
    }

    private static WorkbookCellCheckResult Check(Func<(byte[]? Original, byte[]? Edited)> read, IEnumerable<string> listedCells)
    {
        var findings = new CellCheckFindings();
        List<ChangedCell> cells = [];
        List<MovedResult> moved = [];
        try
        {
            (byte[]? originalBytes, byte[]? editedBytes) = read();
            CellCheckPackage? originalPackage = CellCheckPackage.Read(originalBytes, true, findings);
            CellCheckPackage? editedPackage = CellCheckPackage.Read(editedBytes, false, findings);
            if (originalPackage is not null && editedPackage is not null)
            {
                Compare(originalPackage, editedPackage, listedCells, findings, cells, moved);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            findings.Add(CellCheckFindingKind.CheckFailed, CellCheckFindings.WHOLE_FILE, null,
                $"The check could not finish reading the workbooks, so it cannot accept Inia's workbook. {CellCheckFindings.AGAIN} If the check fails again, a person needs to look at the original workbook.");
        }

        return new WorkbookCellCheckResult(findings.Refusals, findings.Warnings, cells, moved);
    }

    private static void Compare(
        CellCheckPackage original,
        CellCheckPackage edited,
        IEnumerable<string> listedCells,
        CellCheckFindings findings,
        List<ChangedCell> cells,
        List<MovedResult> moved)
    {
        CellCheckWorkbook? originalWorkbook = CellCheckWorkbook.Read(original);
        if (originalWorkbook is null)
        {
            findings.Unreadable(true, CellCheckWorkbook.WORKBOOK_PART, "has no workbook part the check can read");
            return;
        }

        CellCheckWorkbook? editedWorkbook = CellCheckWorkbook.Read(edited);
        if (editedWorkbook is null)
        {
            findings.Unreadable(false, CellCheckWorkbook.WORKBOOK_PART, "has no workbook part the check can read");
            return;
        }

        Dictionary<string, HashSet<CellPosition>> listed = Listed(listedCells, originalWorkbook, findings);
        bool chainRemoved = original.Has(CellCheckWorkbook.CALC_CHAIN_PART) && !edited.Has(CellCheckWorkbook.CALC_CHAIN_PART);
        foreach (string part in original.Parts.Where(part => !edited.Has(part) && !(chainRemoved && part == CellCheckWorkbook.CALC_CHAIN_PART)))
        {
            findings.Add(CellCheckFindingKind.PartRemoved, part, null, $"{part} was removed. A workbook edit changes cells only. {CellCheckFindings.AGAIN}");
        }

        foreach (string part in edited.Parts.Where(part => !original.Has(part)))
        {
            findings.Add(CellCheckFindingKind.PartAdded, part, null, $"{part} was added. A workbook edit changes cells only. {CellCheckFindings.AGAIN}");
        }

        var reach = new FormulaReach(editedWorkbook.Names, editedWorkbook.TableNames());
        foreach (string part in original.Parts.Where(edited.Has).Order(StringComparer.Ordinal))
        {
            if (findings.RefusalsFull)
            {
                break;
            }

            bool same = original.SameContent(part, edited);
            if (part == CellCheckWorkbook.WORKBOOK_RELATIONSHIPS_PART && (chainRemoved || !same))
            {
                CompareWithoutChain(original, edited, part, chainRemoved, CellCheckWorkbook.Relationship, IsChainRelationship, findings);
            }
            else if (part == CellCheckWorkbook.CONTENT_TYPES_PART && (chainRemoved || !same))
            {
                CompareWithoutChain(original, edited, part, chainRemoved, CellCheckWorkbook.ContentTypes + OVERRIDE, IsChainContentType, findings);
            }
            else if (same)
            {
                continue;
            }
            else if (part == CellCheckWorkbook.WORKBOOK_PART)
            {
                CompareWorkbookPart(original, edited, findings);
            }
            else if (originalWorkbook.SheetNames.TryGetValue(part, out string? sheet))
            {
                CompareSheet(part, sheet, listed, original, edited, originalWorkbook, editedWorkbook, reach, findings, cells, moved);
            }
            else
            {
                findings.Add(CellCheckFindingKind.PartChanged, part, null, $"{part} changed, and a workbook edit leaves it as it was. {CellCheckFindings.AGAIN}");
            }
        }
    }

    private static void CompareSheet(
        string part,
        string sheet,
        Dictionary<string, HashSet<CellPosition>> listed,
        CellCheckPackage original,
        CellCheckPackage edited,
        CellCheckWorkbook originalWorkbook,
        CellCheckWorkbook editedWorkbook,
        FormulaReach reach,
        CellCheckFindings findings,
        List<ChangedCell> cells,
        List<MovedResult> moved)
    {
        IReadOnlySet<CellPosition> sheetListed = listed.TryGetValue(part, out HashSet<CellPosition>? positions) ? positions : [];
        try
        {
            new SheetComparison(part, sheet, sheetListed, originalWorkbook, editedWorkbook, reach, findings, cells, moved).Run(original, edited);
        }
        catch (SheetUnreadableException exception) when (exception.Original)
        {
            findings.Unreadable(true, part, $"has a worksheet, {sheet}, that is not well-formed XML");
        }
        catch (SheetUnreadableException)
        {
            findings.Add(CellCheckFindingKind.PartChanged, part, null, $"{part} changed and cannot be read as a worksheet. {CellCheckFindings.AGAIN}");
        }
    }

    private static Dictionary<string, HashSet<CellPosition>> Listed(IEnumerable<string> listedCells, CellCheckWorkbook workbook, CellCheckFindings findings)
    {
        Dictionary<string, HashSet<CellPosition>> listed = new(StringComparer.Ordinal);
        foreach (string text in listedCells)
        {
            if (SheetCell.Parse(text) is not { } cell)
            {
                findings.Add(CellCheckFindingKind.ListedCellInvalid, CellCheckFindings.WHOLE_FILE, text,
                    $"{text} is not a cell. List each changed cell with its sheet, such as Sheet1!B4 or 'Sheet name'!B4.");
                continue;
            }

            if (!workbook.SheetParts.TryGetValue(cell.Sheet, out string? part))
            {
                findings.Add(CellCheckFindingKind.ListedCellInvalid, CellCheckFindings.WHOLE_FILE, text,
                    $"{text} names a sheet the workbook does not have (it has {string.Join(", ", workbook.SheetParts.Keys)}). List the cell with its sheet's name.");
                continue;
            }

            if (!listed.TryGetValue(part, out HashSet<CellPosition>? positions))
            {
                positions = [];
                listed[part] = positions;
            }

            _ = positions.Add(cell.Cell);
        }

        return listed;
    }

    private static void CompareWorkbookPart(CellCheckPackage original, CellCheckPackage edited, CellCheckFindings findings)
    {
        string part = CellCheckWorkbook.WORKBOOK_PART;
        XElement? originalRoot = original.Xml(part)?.Root;
        XElement? editedRoot = edited.Xml(part)?.Root;
        if (originalRoot is null || editedRoot is null)
        {
            findings.Unreadable(originalRoot is null, part, $"has a workbook part ({part}) that cannot be read");
            return;
        }

        XName calcName = CellCheckWorkbook.SpreadsheetMl + CALC_PROPERTIES;
        XElement? originalCalc = originalRoot.Element(calcName);
        XElement? editedCalc = editedRoot.Element(calcName);
        originalCalc?.Remove();
        editedCalc?.Remove();

        List<XElement> before = [.. originalRoot.Elements()];
        List<XElement> after = [.. editedRoot.Elements()];
        int differing = Enumerable.Range(0, Math.Max(before.Count, after.Count))
            .FirstOrDefault(index => index >= before.Count || index >= after.Count || !XmlEquality.Same(before[index], after[index]), -1);
        if (differing >= 0 || !XmlEquality.SameAttributes(originalRoot, editedRoot))
        {
            string element = differing >= 0 ? (after.Count > before.Count || differing >= before.Count ? after[differing] : before[differing]).Name.LocalName : originalRoot.Name.LocalName;
            string message = element == DEFINED_NAMES
                ? $"The defined names in {part} changed. A workbook edit changes cells only; keep the names as they were."
                : $"{part} changed in {element}. Only its calculation settings may change. {CellCheckFindings.AGAIN}";
            findings.Add(CellCheckFindingKind.PartChanged, part, null, message);
            return;
        }

        if (!CalcAllowed(originalCalc, editedCalc))
        {
            findings.Add(CellCheckFindingKind.PartChanged, part, null,
                $"The calculation settings in {part} changed beyond recalculating on open (fullCalcOnLoad). {CellCheckFindings.AGAIN}");
        }
    }

    /// <summary>The calculation settings change only by gaining fullCalcOnLoad, which xlsx-edit and xlsx-recalc set so Excel recalculates on open.</summary>
    private static bool CalcAllowed(XElement? original, XElement? edited)
    {
        if (XmlEquality.Same(original, edited))
        {
            return true;
        }

        if (edited is null)
        {
            return false;
        }

        XElement before = original ?? new XElement(edited.Name);
        return XmlEquality.SameAttributes(before, edited, FULL_CALC_ON_LOAD)
            && _trueValues.Contains((string?)edited.Attribute(FULL_CALC_ON_LOAD))
            && XmlEquality.SameSequence([.. before.Elements()], [.. edited.Elements()]);
    }

    private static void CompareWithoutChain(
        CellCheckPackage original,
        CellCheckPackage edited,
        string part,
        bool chainRemoved,
        XName entryName,
        Func<XElement, bool> namesChain,
        CellCheckFindings findings)
    {
        XElement? originalRoot = original.Xml(part)?.Root;
        XElement? editedRoot = edited.Xml(part)?.Root;
        if (originalRoot is null)
        {
            findings.Unreadable(true, part, $"has a part ({part}) that cannot be read");
            return;
        }

        if (editedRoot is not null && chainRemoved)
        {
            foreach (XElement entry in originalRoot.Elements(entryName).Where(namesChain).ToList())
            {
                entry.Remove();
            }
        }

        if (editedRoot is null || !XmlEquality.Same(originalRoot, editedRoot))
        {
            string message = chainRemoved
                ? $"{part} changed beyond dropping the calculation chain ({CellCheckWorkbook.CALC_CHAIN_PART}), or still names it. {CellCheckFindings.AGAIN}"
                : $"{part} changed, and a workbook edit leaves it as it was. {CellCheckFindings.AGAIN}";
            findings.Add(CellCheckFindingKind.PartChanged, part, null, message);
        }
    }

    private static bool IsChainRelationship(XElement relationship)
    {
        string target = ((string?)relationship.Attribute(CellCheckWorkbook.TARGET_ATTRIBUTE) ?? string.Empty).TrimStart('/');
        return target == CALC_CHAIN_TARGET || target == CellCheckWorkbook.CALC_CHAIN_PART;
    }

    private static bool IsChainContentType(XElement contentType)
    {
        return (string?)contentType.Attribute(PART_NAME_ATTRIBUTE) == "/" + CellCheckWorkbook.CALC_CHAIN_PART;
    }
}
