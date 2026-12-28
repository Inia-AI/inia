using System.Globalization;
using System.Xml.Linq;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>
/// Compares one worksheet part that changed, streaming both copies a row at a time. Outside <c>sheetData</c> only the
/// dimension may change, and only to take in a new listed cell; a row only drops or widens its <c>spans</c>; a listed
/// cell changes its value and plain formula and keeps its format; any other formula cell changes its stored result
/// only, except the cell that takes over a shared formula whose first cell was edited. What <c>xlsx-edit</c> refuses
/// to edit is refused here too: a table header, a merged cell other than the first, a cell of an array formula or a
/// what-if data table, a locked cell on a protected sheet, and the first cell of a shared formula that has a whole
/// row or column reference.
/// </summary>
internal sealed class SheetComparison
{
    private const string DIMENSION = "dimension";
    private const string SHEET_DATA = "sheetData";
    private const string COLUMNS = "cols";
    private const string COLUMN = "col";
    private const string MERGED_CELLS = "mergeCells";
    private const string MERGED_CELL = "mergeCell";
    private const string SHEET_PROTECTION = "sheetProtection";
    private const string PROTECTED_SHEET = "sheet";
    private const string SPANS = "spans";
    private const string CUSTOM_FORMAT = "customFormat";
    private const string COLUMN_MIN = "min";
    private const string COLUMN_MAX = "max";
    private const string COLUMN_STYLE = "style";
    private const string NO_STYLE = "0";
    private const string NUMBER_TYPE = "n";
    private const string CELL_METADATA = "cm";
    private const string VALUE_METADATA = "vm";
    private const string ARRAY_TYPE = "array";
    private const string DATA_TABLE_TYPE = "dataTable";
    private const string ONLY_CELLS = "Only cell values and formulas may change; edit the original workbook again with xlsx-edit.";

    private static readonly string[] _contentAttributes = [CellContent.TYPE, CELL_METADATA, VALUE_METADATA];
    private static readonly string[] _resultTypes = [NUMBER_TYPE, "b", "e", "str"];
    private static readonly string[] _trueValues = ["1", "true"];

    private readonly string _part;
    private readonly string _sheet;
    private readonly IReadOnlySet<CellPosition> _listed;
    private readonly CellCheckWorkbook _originalWorkbook;
    private readonly CellCheckWorkbook _editedWorkbook;
    private readonly FormulaReach _reach;
    private readonly CellCheckFindings _findings;
    private readonly List<ChangedCell> _cells;
    private readonly List<MovedResult> _moved;
    private readonly SharedFormulas _originalShared = new();
    private readonly SharedFormulas _editedShared = new();
    private readonly Dictionary<string, (CellPosition Master, string Text)> _handedOver = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CellPosition Cell, string? Range)> _heirs = new(StringComparer.Ordinal);
    private readonly List<CellPosition> _newCells = [];
    private readonly List<ListedEdit> _listedEdits = [];
    private readonly List<FormulaBlock> _blocks = [];
    private List<XElement> _columns = [];

    public SheetComparison(
        string part,
        string sheet,
        IReadOnlySet<CellPosition> listed,
        CellCheckWorkbook originalWorkbook,
        CellCheckWorkbook editedWorkbook,
        FormulaReach reach,
        CellCheckFindings findings,
        List<ChangedCell> cells,
        List<MovedResult> moved)
    {
        _part = part;
        _sheet = sheet;
        _listed = listed;
        _originalWorkbook = originalWorkbook;
        _editedWorkbook = editedWorkbook;
        _reach = reach;
        _findings = findings;
        _cells = cells;
        _moved = moved;
    }

    private static XName Row => CellCheckWorkbook.SpreadsheetMl + "row";

    private static XName Cell => CellContent.Cell;

    /// <exception cref="SheetUnreadableException">One copy of the part is not well-formed XML.</exception>
    public void Run(CellCheckPackage originalPackage, CellCheckPackage editedPackage)
    {
        using SheetStream original = SheetStream.Open(originalPackage, _part);
        using SheetStream edited = SheetStream.Open(editedPackage, _part);
        if (!SameShells(original, edited))
        {
            return;
        }

        _columns = [.. original.Outside.Where(element => element.Name == CellCheckWorkbook.SpreadsheetMl + COLUMNS)
            .Elements(CellCheckWorkbook.SpreadsheetMl + COLUMN)];
        if (!WalkRows(original, edited) || !SameOutside(original, edited))
        {
            return;
        }

        CompareDimension(original.Outside, edited.Outside);
        CheckSharedGroups();
        CheckListedCells(original.Outside, edited.Outside);
    }

    private bool SameShells(SheetStream original, SheetStream edited)
    {
        if (original.SheetData is null)
        {
            RefuseOriginal("has no cells (no sheetData)");
            return false;
        }

        if (edited.SheetData is null || original.Root.Name != edited.Root.Name || !XmlEquality.SameAttributes(original.Root, edited.Root)
            || !XmlEquality.SameAttributes(original.SheetData, edited.SheetData))
        {
            RefuseSheet(SHEET_DATA);
            return false;
        }

        return true;
    }

    private bool WalkRows(SheetStream original, SheetStream edited)
    {
        XElement? originalRow = original.NextRow();
        XElement? editedRow = edited.NextRow();
        int originalPrevious = 0;
        int editedPrevious = 0;
        while (originalRow is not null || editedRow is not null)
        {
            if (_findings.RefusalsFull)
            {
                return false;
            }

            int originalNumber = 0;
            int editedNumber = 0;
            if (originalRow is not null)
            {
                if (RowNumber(originalRow, originalPrevious, true) is not { } number)
                {
                    return false;
                }

                originalNumber = number;
            }

            if (editedRow is not null)
            {
                if (RowNumber(editedRow, editedPrevious, false) is not { } number)
                {
                    return false;
                }

                editedNumber = number;
            }

            if (originalRow is not null && (editedRow is null || originalNumber < editedNumber))
            {
                RemovedRow(originalNumber, originalRow);
                originalPrevious = originalNumber;
                originalRow = original.NextRow();
            }
            else if (editedRow is not null && (originalRow is null || editedNumber < originalNumber))
            {
                CompareNewRow(editedNumber, editedRow);
                editedPrevious = editedNumber;
                editedRow = edited.NextRow();
            }
            else
            {
                CompareRow(editedNumber, originalRow!, editedRow!);
                originalPrevious = originalNumber;
                editedPrevious = editedNumber;
                originalRow = original.NextRow();
                editedRow = edited.NextRow();
            }
        }

        return true;
    }

    /// <summary>The row's number, after it is checked to follow the previous row and to hold cells of its own row, each once.</summary>
    private int? RowNumber(XElement row, int previous, bool original)
    {
        HashSet<CellPosition> seen = [];
        if (row.Name == Row
            && int.TryParse((string?)row.Attribute(CellContent.REFERENCE), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            && number > previous
            && row.Elements(Cell).All(cell => CellContent.Position(cell) is { } position && position.Row == number && seen.Add(position)))
        {
            return number;
        }

        if (original)
        {
            RefuseOriginal("has rows out of order, or rows and cells with no reference or held twice");
        }
        else
        {
            _findings.Add(CellCheckFindingKind.PartChanged, _part, null,
                $"{_sheet} has rows out of order, or rows and cells with no reference or held twice, so its cells cannot be compared. {CellCheckFindings.AGAIN}");
        }

        return null;
    }

    private void RemovedRow(int number, XElement row)
    {
        Register(row, true);
        if (!row.Elements(Cell).Any())
        {
            _findings.Add(CellCheckFindingKind.PartChanged, _part, null, $"Row {number} of {_sheet} was removed. {ONLY_CELLS}");
        }

        foreach (XElement cell in row.Elements(Cell))
        {
            RefuseRemoved(CellContent.Position(cell)!.Value);
        }
    }

    private void CompareRow(int number, XElement originalRow, XElement editedRow)
    {
        Register(originalRow, true);
        Register(editedRow, false);
        if (XNode.DeepEquals(originalRow, editedRow))
        {
            return;
        }

        if (!XmlEquality.SameAttributes(originalRow, editedRow, SPANS) || !SpansWidened(originalRow, editedRow)
            || !XmlEquality.SameSequence([.. originalRow.Elements().Where(child => child.Name != Cell)], [.. editedRow.Elements().Where(child => child.Name != Cell)]))
        {
            _findings.Add(CellCheckFindingKind.PartChanged, _part, null,
                $"Row {number} of {_sheet} changed its settings, such as its height, format or visibility. {ONLY_CELLS}");
            return;
        }

        Dictionary<CellPosition, XElement> originalCells = originalRow.Elements(Cell).ToDictionary(cell => CellContent.Position(cell)!.Value);
        Dictionary<CellPosition, XElement> editedCells = editedRow.Elements(Cell).ToDictionary(cell => CellContent.Position(cell)!.Value);
        List<CellPosition> originalOrder = [.. originalRow.Elements(Cell).Select(cell => CellContent.Position(cell)!.Value)];
        List<CellPosition> editedOrder = [.. editedRow.Elements(Cell).Select(cell => CellContent.Position(cell)!.Value)];
        if (!editedOrder.Where(originalCells.ContainsKey).SequenceEqual(originalOrder.Where(editedCells.ContainsKey)))
        {
            RefuseSheet(SHEET_DATA);
            return;
        }

        foreach (CellPosition position in originalOrder.Where(position => !editedCells.ContainsKey(position)))
        {
            RefuseRemoved(position);
        }

        foreach (CellPosition position in editedOrder)
        {
            if (originalCells.TryGetValue(position, out XElement? originalCell))
            {
                CompareCell(position, originalCell, editedCells[position]);
            }
            else
            {
                CompareNewCell(position, editedCells[position], originalRow);
            }
        }
    }

    private void CompareNewRow(int number, XElement editedRow)
    {
        Register(editedRow, false);
        if (editedRow.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration && attribute.Name.LocalName is not CellContent.REFERENCE and not SPANS)
            || editedRow.Elements().Any(child => child.Name != Cell))
        {
            _findings.Add(CellCheckFindingKind.PartChanged, _part, null,
                $"Row {number} of {_sheet} was added with settings of its own, such as a height or a format. {ONLY_CELLS}");
            return;
        }

        foreach (XElement cell in editedRow.Elements(Cell))
        {
            CompareNewCell(CellContent.Position(cell)!.Value, cell, null);
        }
    }

    /// <summary>Notes the row's shared formulas, and in the original its array formulas and data tables, in the order the part holds them.</summary>
    private void Register(XElement row, bool original)
    {
        SharedFormulas shared = original ? _originalShared : _editedShared;
        foreach (XElement cell in row.Elements(Cell))
        {
            CellPosition position = CellContent.Position(cell)!.Value;
            shared.Register(cell, position);
            if (original && cell.Element(CellContent.Formula) is { } formula && (string?)formula.Attribute(CellContent.TYPE) is ARRAY_TYPE or DATA_TABLE_TYPE
                && CellBox.Parse((string?)formula.Attribute(CellContent.RANGE)) is { } box)
            {
                _blocks.Add(new FormulaBlock((string)formula.Attribute(CellContent.TYPE)!, position, box));
            }
        }
    }

    private void CompareNewCell(CellPosition position, XElement editedCell, XElement? originalRow)
    {
        string name = SheetCell.Name(_sheet, position);
        if (!_listed.Contains(position))
        {
            _findings.Add(CellCheckFindingKind.UnlistedCellChanged, _part, name, UnlistedMessage(name));
            return;
        }

        if (((string?)editedCell.Attribute(CellContent.STYLE) ?? NO_STYLE) != NewCellStyle(position, originalRow))
        {
            _findings.Add(CellCheckFindingKind.CellFormatChanged, _part, name, FormatMessage(name));
            return;
        }

        if (editedCell.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration && attribute.Name.LocalName is not CellContent.REFERENCE and not CellContent.STYLE and not CellContent.TYPE)
            || editedCell.Elements().Any(child => !IsContent(child)))
        {
            _findings.Add(CellCheckFindingKind.UnlistedCellChanged, _part, name,
                $"{name} was added with settings beyond its value and formula. {CellCheckFindings.AGAIN}");
            return;
        }

        _newCells.Add(position);
        RecordListedChange(position, null, editedCell);
    }

    private void CompareCell(CellPosition position, XElement originalCell, XElement editedCell)
    {
        string name = SheetCell.Name(_sheet, position);
        if ((string?)originalCell.Attribute(CellContent.STYLE) != (string?)editedCell.Attribute(CellContent.STYLE))
        {
            _findings.Add(CellCheckFindingKind.CellFormatChanged, _part, name, FormatMessage(name));
            return;
        }

        if (!XmlEquality.SameAttributes(originalCell, editedCell, _contentAttributes)
            || !XmlEquality.SameSequence([.. originalCell.Elements().Where(child => !IsContent(child))], [.. editedCell.Elements().Where(child => !IsContent(child))]))
        {
            _findings.Add(CellCheckFindingKind.UnlistedCellChanged, _part, name,
                $"{name} changed beyond its value and formula. {CellCheckFindings.AGAIN}");
            return;
        }

        bool listed = _listed.Contains(position);
        if (listed && !IsShared(editedCell))
        {
            RecordListedChange(position, originalCell, editedCell);
        }
        else
        {
            CompareUnlistedCell(position, name, originalCell, editedCell, listed);
        }
    }

    /// <summary>
    /// A cell that was not listed, or a listed cell that still belongs to a shared formula, as the cell that takes the
    /// group's formula over does: only its stored result may change.
    /// </summary>
    private void CompareUnlistedCell(CellPosition position, string name, XElement originalCell, XElement editedCell, bool listed)
    {
        XElement? originalFormula = originalCell.Element(CellContent.Formula);
        XElement? editedFormula = editedCell.Element(CellContent.Formula);
        if (originalFormula is null || editedFormula is null)
        {
            if (originalFormula is not null || editedFormula is not null || !SameContent(originalCell, editedCell))
            {
                RefuseUnlisted(name, listed);
            }

            return;
        }

        string? formula = _editedShared.FormulaOf(editedCell, position);
        if (formula != _originalShared.FormulaOf(originalCell, position) || !SameFormulaElement(position, originalFormula, editedFormula)
            || (string?)originalCell.Attribute(CELL_METADATA) != (string?)editedCell.Attribute(CELL_METADATA)
            || (string?)originalCell.Attribute(VALUE_METADATA) != (string?)editedCell.Attribute(VALUE_METADATA)
            || !ResultOnly(originalCell, editedCell))
        {
            RefuseUnlisted(name, listed);
            return;
        }

        string? oldValue = CellContent.Value(originalCell, _originalWorkbook.SharedStrings);
        string? newValue = CellContent.Value(editedCell, _editedWorkbook.SharedStrings);
        if (oldValue != newValue || (string?)originalCell.Attribute(CellContent.TYPE) != (string?)editedCell.Attribute(CellContent.TYPE))
        {
            _moved.Add(new MovedResult(name, formula ?? string.Empty, oldValue, newValue));
        }
    }

    /// <summary>
    /// A formula keeps its element, except the cell that takes over a shared formula after the group's first cell was
    /// edited: it gains the group's text and a range, checked against the group once the sheet is read.
    /// </summary>
    private bool SameFormulaElement(CellPosition position, XElement original, XElement edited)
    {
        if (!XmlEquality.SameAttributes(original, edited, CellContent.RANGE))
        {
            return false;
        }

        bool originalText = original.Value.Length > 0;
        bool editedText = edited.Value.Length > 0;
        if (originalText == editedText)
        {
            return (string?)original.Attribute(CellContent.RANGE) == (string?)edited.Attribute(CellContent.RANGE);
        }

        if (originalText || (string?)edited.Attribute(CellContent.TYPE) != CellContent.SHARED_TYPE
            || (string?)edited.Attribute(CellContent.SHARED_INDEX) is not { } index || !_handedOver.ContainsKey(index) || !_heirs.TryAdd(index, (position, (string?)edited.Attribute(CellContent.RANGE))))
        {
            return false;
        }

        return true;
    }

    /// <summary>A formula cell's stored result changes alone: its value and type, and an inline string a write-back drops.</summary>
    private static bool ResultOnly(XElement original, XElement edited)
    {
        string? editedType = (string?)edited.Attribute(CellContent.TYPE);
        if (editedType != (string?)original.Attribute(CellContent.TYPE) && editedType is not null && !_resultTypes.Contains(editedType))
        {
            return false;
        }

        XElement? editedInline = edited.Element(CellContent.InlineString);
        return editedInline is null || XmlEquality.Same(original.Element(CellContent.InlineString), editedInline);
    }

    private static bool SameContent(XElement original, XElement edited)
    {
        return _contentAttributes.All(attribute => (string?)original.Attribute(attribute) == (string?)edited.Attribute(attribute))
            && XmlEquality.SameSequence([.. original.Elements().Where(IsContent)], [.. edited.Elements().Where(IsContent)]);
    }

    private void RecordListedChange(CellPosition position, XElement? originalCell, XElement editedCell)
    {
        if (originalCell is not null && SameContent(originalCell, editedCell))
        {
            return;
        }

        XElement? originalFormula = originalCell?.Element(CellContent.Formula);
        if (originalFormula is not null && (string?)originalFormula.Attribute(CellContent.TYPE) == CellContent.SHARED_TYPE && originalFormula.Value.Length > 0
            && (string?)originalFormula.Attribute(CellContent.SHARED_INDEX) is { } index)
        {
            _handedOver[index] = (position, originalFormula.Value);
        }

        string name = SheetCell.Name(_sheet, position);
        if ((editedCell.Element(CellContent.Formula) is { } plain && plain.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration))
            || editedCell.Attribute(CELL_METADATA) is not null || editedCell.Attribute(VALUE_METADATA) is not null)
        {
            _findings.Add(CellCheckFindingKind.FormulaSettingsChanged, _part, name, FormulaSettingsMessage(name));
            return;
        }

        string? oldValue = originalCell is null ? null : CellContent.Value(originalCell, _originalWorkbook.SharedStrings);
        string? oldFormula = originalCell is null ? null : _originalShared.FormulaOf(originalCell, position);
        string? newValue = CellContent.Value(editedCell, _editedWorkbook.SharedStrings);
        string? newFormula = _editedShared.FormulaOf(editedCell, position);
        bool changed = oldValue != newValue || oldFormula != newFormula;
        _listedEdits.Add(new ListedEdit(position, name, (string?)editedCell.Attribute(CellContent.STYLE) ?? NO_STYLE,
            (string?)originalFormula?.Attribute(CellContent.TYPE), changed && newFormula is null ? newValue : null));
        if (!changed)
        {
            return;
        }

        _cells.Add(new ChangedCell(name, oldValue, oldFormula, newValue, newFormula));
        if (newFormula is not null && newFormula != oldFormula)
        {
            CheckFormula(name, newFormula);
        }
    }

    private void CheckFormula(string name, string formula)
    {
        if (FormulaReach.InvisibleCharacter(formula) is { } invisible)
        {
            _findings.Add(CellCheckFindingKind.OutsideReach, _part, name,
                $"{name}: the formula has an invisible character (U+{invisible:X4}) outside its strings, which can hide a name or a call from this check. Write the formula without it.");
        }
        else if (_reach.Outside(formula, _sheet) is { } reach)
        {
            _findings.Add(CellCheckFindingKind.OutsideReach, _part, name,
                $"{name}: the formula {reach}, which can send the workbook's content out or bring outside content in when the analyst opens the file. Write the value the documents give instead.");
        }

        foreach (string prefixed in FormulaReach.UnprefixedFunctions(formula))
        {
            string bare = prefixed[(prefixed.LastIndexOf('.') + 1)..];
            _findings.Add(CellCheckFindingKind.MissingFunctionPrefix, _part, name,
                $"{name}: the formula calls {bare} without the prefix Excel stores ({prefixed}), so Excel shows #NAME? in the cell. Write the formula with xlsx-edit, which adds the prefix.");
        }
    }

    private bool SameOutside(SheetStream original, SheetStream edited)
    {
        if (original.TextInRows)
        {
            RefuseOriginal("has text between the rows of its cells");
            return false;
        }

        if (edited.TextInRows)
        {
            RefuseSheet("text between its rows");
            return false;
        }

        if (original.SheetDataCount > 1 || original.Outside.Count(IsDimension) > 1)
        {
            RefuseOriginal("has a second set of cells (sheetData) or a second dimension");
            return false;
        }

        if (edited.SheetDataCount > 1)
        {
            RefuseSheet("a second " + SHEET_DATA);
            return false;
        }

        if (edited.Outside.Count(IsDimension) > 1)
        {
            RefuseSheet("a second " + DIMENSION);
            return false;
        }

        List<XElement> originalRest = [.. original.Outside.Where(element => !IsDimension(element))];
        List<XElement> editedRest = [.. edited.Outside.Where(element => !IsDimension(element))];
        int differing = Enumerable.Range(0, Math.Max(originalRest.Count, editedRest.Count))
            .FirstOrDefault(index => index >= originalRest.Count || index >= editedRest.Count || !XmlEquality.Same(originalRest[index], editedRest[index]), -1);
        if (differing >= 0)
        {
            RefuseSheet((editedRest.Count > originalRest.Count || differing >= originalRest.Count ? editedRest[differing] : originalRest[differing]).Name.LocalName);
            return false;
        }

        return true;
    }

    private void CompareDimension(List<XElement> originalOutside, List<XElement> editedOutside)
    {
        XElement? original = originalOutside.FirstOrDefault(IsDimension);
        XElement? edited = editedOutside.FirstOrDefault(IsDimension);
        if (XmlEquality.Same(original, edited))
        {
            return;
        }

        CellBox? originalBox = CellBox.Parse((string?)original?.Attribute(CellContent.RANGE));
        CellBox? editedBox = CellBox.Parse((string?)edited?.Attribute(CellContent.RANGE));
        bool widened = originalBox is { } before && editedBox is { } after
            && XmlEquality.SameAttributes(original!, edited!, CellContent.RANGE)
            && after.Contains(before)
            && _newCells.Aggregate(before, (box, cell) => box.Union(CellBox.Of(cell))).Contains(after);
        if (!widened)
        {
            RefuseSheet(DIMENSION);
        }
    }

    /// <summary>
    /// Once the sheet is read: each shared formula has one cell with its text, a cell that took a group over holds the
    /// range of the cells still in the group, and no group whose formula cannot be moved was handed over.
    /// </summary>
    private void CheckSharedGroups()
    {
        if (_originalShared.Groups.Values.Any(group => group.Masters > 1 || group.MemberBeforeMaster))
        {
            RefuseOriginal("has a shared formula held by two cells, or a cell of a shared formula before the cell that holds its text");
        }

        foreach (SharedGroup group in _editedShared.Groups.Values)
        {
            if (group.Masters > 1 && group.SecondMaster is { } second)
            {
                string name = SheetCell.Name(_sheet, second);
                _findings.Add(CellCheckFindingKind.FormulaSettingsChanged, _part, name,
                    $"{name} holds the text of a shared formula that another cell already holds. {CellCheckFindings.AGAIN}");
            }
            else if (group.MemberBeforeMaster)
            {
                _findings.Add(CellCheckFindingKind.FormulaSettingsChanged, _part, null,
                    $"{_sheet} has a cell of a shared formula before the cell that holds its text. {CellCheckFindings.AGAIN}");
            }
        }

        foreach ((string index, (CellPosition cell, string? range)) in _heirs)
        {
            string? groupRange = _editedShared.Groups.TryGetValue(index, out SharedGroup? group) ? group.Box?.Span() : null;
            if (range != groupRange)
            {
                string name = SheetCell.Name(_sheet, cell);
                _findings.Add(CellCheckFindingKind.FormulaSettingsChanged, _part, name,
                    $"{name} took over a shared formula with the range {range}, but the cells that still share it cover {groupRange}. {CellCheckFindings.AGAIN}");
            }
        }

        foreach ((string index, (CellPosition master, string text)) in _handedOver)
        {
            if (_originalShared.Groups.TryGetValue(index, out SharedGroup? group) && group.Members > 1 && FormulaReach.HasRelativeWholeLine(text))
            {
                string name = SheetCell.Name(_sheet, master);
                _findings.Add(CellCheckFindingKind.CellNotEditable, _part, name,
                    $"{name} holds the formula its neighbours share, and the formula has a whole-column or whole-row reference that cannot be moved to them. Leave the cell as it was for the analyst.");
            }
        }
    }

    /// <summary>The listed cells that changed, checked against what <c>xlsx-edit</c> refuses to edit and against the sheet's lists of allowed values.</summary>
    private void CheckListedCells(List<XElement> originalOutside, List<XElement> editedOutside)
    {
        if (_listedEdits.Count == 0)
        {
            return;
        }

        List<CellBox> merged = [.. originalOutside.Where(element => element.Name == CellCheckWorkbook.SpreadsheetMl + MERGED_CELLS)
            .Elements(CellCheckWorkbook.SpreadsheetMl + MERGED_CELL)
            .Select(cell => CellBox.Parse((string?)cell.Attribute(CellContent.RANGE)))
            .OfType<CellBox>()];
        bool sheetProtected = _trueValues.Contains((string?)originalOutside
            .FirstOrDefault(element => element.Name == CellCheckWorkbook.SpreadsheetMl + SHEET_PROTECTION)?.Attribute(PROTECTED_SHEET));
        IReadOnlyDictionary<CellPosition, string> headers = _originalWorkbook.TableHeaders(_part);
        foreach (ListedEdit edit in _listedEdits)
        {
            if (NotEditable(edit, merged, sheetProtected, headers) is { } reason)
            {
                _findings.Add(CellCheckFindingKind.CellNotEditable, _part, edit.Name, reason);
                continue;
            }

            if (edit.Value is not null
                && ListValidation.AllowedValuesIfOutside(editedOutside, _sheet, edit.Position, edit.Value, _editedWorkbook) is { } allowed)
            {
                _findings.Add(CellCheckFindingKind.ValueOutsideList, _part, edit.Name,
                    $"{edit.Name} holds {edit.Value}, which is not in the cell's list of allowed values ({string.Join(", ", allowed)}). Excel keeps it, but the analyst could not have chosen it; use a value from the list unless the documents give another.");
            }
        }
    }

    private string? NotEditable(ListedEdit edit, List<CellBox> merged, bool sheetProtected, IReadOnlyDictionary<CellPosition, string> headers)
    {
        if (headers.TryGetValue(edit.Position, out string? table))
        {
            return $"{edit.Name} is a header of the table {table}; a new header renames the table's column, which a workbook edit does not do. Leave the header as it was.";
        }

        if (merged.Where(box => box.Contains(edit.Position) && edit.Position != new CellPosition(box.FirstColumn, box.FirstRow)).Select(box => (CellBox?)box).FirstOrDefault() is { } mergedBox)
        {
            string first = SheetCell.Name(_sheet, new CellPosition(mergedBox.FirstColumn, mergedBox.FirstRow));
            return $"{edit.Name} is inside the merged cells {mergedBox.Span()}, where only {first} holds a value. Write the value in {first} instead.";
        }

        foreach (FormulaBlock block in _blocks.Where(block => block.Box.Contains(edit.Position)))
        {
            string anchor = SheetCell.Name(_sheet, block.Anchor);
            if (block.Type == DATA_TABLE_TYPE)
            {
                return $"{edit.Name} is part of the what-if data table in {anchor}, which Excel changes only as a whole. Leave the cell as it was.";
            }

            if (block.Anchor != edit.Position || block.Box != CellBox.Of(edit.Position))
            {
                return $"{edit.Name} is part of the array formula in {anchor}, which Excel changes only as a whole. Leave the cell as it was.";
            }
        }

        if (edit.OriginalFormulaType == DATA_TABLE_TYPE)
        {
            return $"{edit.Name} is part of a what-if data table, which Excel changes only as a whole. Leave the cell as it was.";
        }

        if (sheetProtected && Locked(edit.Style))
        {
            return $"{_sheet} is protected and {edit.Name} is locked, so only the analyst can change it in Excel. Leave the cell as it was.";
        }

        return null;
    }

    private bool Locked(string style)
    {
        IReadOnlyList<bool> locked = _originalWorkbook.LockedStyles;
        return !int.TryParse(style, NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index >= locked.Count || locked[index];
    }

    private string NewCellStyle(CellPosition position, XElement? originalRow)
    {
        if (originalRow is not null && _trueValues.Contains((string?)originalRow.Attribute(CUSTOM_FORMAT))
            && (string?)originalRow.Attribute(CellContent.STYLE) is { } rowStyle)
        {
            return rowStyle;
        }

        foreach (XElement column in _columns)
        {
            if (int.TryParse((string?)column.Attribute(COLUMN_MIN), NumberStyles.None, CultureInfo.InvariantCulture, out int min)
                && int.TryParse((string?)column.Attribute(COLUMN_MAX), NumberStyles.None, CultureInfo.InvariantCulture, out int max)
                && min <= position.Column && position.Column <= max && (string?)column.Attribute(COLUMN_STYLE) is { } columnStyle)
            {
                return columnStyle;
            }
        }

        return NO_STYLE;
    }

    private static bool SpansWidened(XElement originalRow, XElement editedRow)
    {
        string? before = (string?)originalRow.Attribute(SPANS);
        string? after = (string?)editedRow.Attribute(SPANS);
        if (after is null || after == before)
        {
            return true;
        }

        return Spans(before) is { } old && Spans(after) is { } wide && wide.First <= old.First && wide.Last >= old.Last;
    }

    private static (int First, int Last)? Spans(string? spans)
    {
        List<int> ends = [];
        foreach (string end in (spans ?? string.Empty).Split([' ', ':'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(end, NumberStyles.None, CultureInfo.InvariantCulture, out int column))
            {
                return null;
            }

            ends.Add(column);
        }

        return ends.Count == 0 ? null : (ends.Min(), ends.Max());
    }

    private static bool IsShared(XElement cell)
    {
        return (string?)cell.Element(CellContent.Formula)?.Attribute(CellContent.TYPE) == CellContent.SHARED_TYPE;
    }

    private static bool IsContent(XElement child)
    {
        return child.Name == CellContent.Formula || child.Name == CellContent.StoredValue || child.Name == CellContent.InlineString;
    }

    private static bool IsDimension(XElement element)
    {
        return element.Name == CellCheckWorkbook.SpreadsheetMl + DIMENSION;
    }

    private void RefuseSheet(string element)
    {
        _findings.Add(CellCheckFindingKind.PartChanged, _part, null, $"{_sheet} changed outside its cells, in {element}. {ONLY_CELLS}");
    }

    private void RefuseOriginal(string reason)
    {
        _findings.Unreadable(true, _part, $"has a worksheet, {_sheet}, that {reason}");
    }

    private void RefuseRemoved(CellPosition position)
    {
        string name = SheetCell.Name(_sheet, position);
        _findings.Add(CellCheckFindingKind.UnlistedCellChanged, _part, name,
            $"{name} was removed from the sheet. Empty a cell with xlsx-edit --clear, which keeps the cell and its format.");
    }

    private void RefuseUnlisted(string name, bool listed)
    {
        _findings.Add(listed ? CellCheckFindingKind.FormulaSettingsChanged : CellCheckFindingKind.UnlistedCellChanged, _part, name,
            listed ? FormulaSettingsMessage(name) : UnlistedMessage(name));
    }

    private static string UnlistedMessage(string name)
    {
        return $"{name} changed and is not one of the listed cells. Edit the original workbook again with xlsx-edit and list every cell you change.";
    }

    private static string FormulaSettingsMessage(string name)
    {
        return $"{name} holds a formula with settings xlsx-edit never writes for a listed cell: shared, array, data table or dynamic array settings. {CellCheckFindings.AGAIN}";
    }

    private static string FormatMessage(string name)
    {
        return $"{name} has a new format. Only a cell's value and formula may change; keep its format as it was.";
    }

    /// <summary>A listed cell that changed, with what the checks after the rows need: its format, its original formula's type and its new plain value.</summary>
    private sealed record ListedEdit(CellPosition Position, string Name, string Style, string? OriginalFormulaType, string? Value);

    /// <summary>An array formula or a what-if data table of the original sheet: the cell that holds it and the cells it fills.</summary>
    private sealed record FormulaBlock(string Type, CellPosition Anchor, CellBox Box);
}
