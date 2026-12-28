using System.Globalization;
using System.Xml.Linq;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>A defined name of the workbook; <see cref="Sheet"/> is the sheet it belongs to, or null for the whole workbook.</summary>
internal sealed record WorkbookDefinedName(string Name, string? Sheet, string Formula);

/// <summary>What the check reads from a package's workbook part: its worksheets, defined names and shared strings.</summary>
internal sealed class CellCheckWorkbook
{
    public const string WORKBOOK_PART = "xl/workbook.xml";
    public const string WORKBOOK_RELATIONSHIPS_PART = "xl/_rels/workbook.xml.rels";
    public const string CONTENT_TYPES_PART = "[Content_Types].xml";
    public const string CALC_CHAIN_PART = "xl/calcChain.xml";
    public const string TARGET_ATTRIBUTE = "Target";

    private const string STYLES_PART = "xl/styles.xml";
    private const string PART_FOLDER = "xl/";
    private const string RELATIONSHIPS_FOLDER = "_rels/";
    private const string RELATIONSHIPS_SUFFIX = ".rels";
    private const string WORKSHEET_TYPE = "/worksheet";
    private const string SHARED_STRINGS_TYPE = "/sharedStrings";
    private const string TABLE_TYPE = "/table";
    private const string EXTERNAL_MODE = "External";
    private const string ID_ATTRIBUTE = "Id";
    private const string TYPE_ATTRIBUTE = "Type";
    private const string TARGET_MODE_ATTRIBUTE = "TargetMode";
    private const string NAME_ATTRIBUTE = "name";
    private const string DISPLAY_NAME_ATTRIBUTE = "displayName";
    private const string LOCAL_SHEET_ATTRIBUTE = "localSheetId";
    private const string HEADER_ROWS_ATTRIBUTE = "headerRowCount";
    private const string NO_HEADER_ROW = "0";
    private const string FIRST_NAMED_STYLE = "0";
    private const string LOCKED_ATTRIBUTE = "locked";
    private const string STYLE_PARENT_ATTRIBUTE = "xfId";
    private const string PARENT_SEGMENT = "..";
    private const string CURRENT_SEGMENT = ".";

    public static readonly XNamespace SpreadsheetMl = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    public static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    public static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";

    private static readonly XNamespace _officeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly string[] _falseValues = ["0", "false"];

    private readonly CellCheckPackage _package;
    private readonly Dictionary<(string Sheet, CellBox Box), IReadOnlyDictionary<CellPosition, string?>> _sheetValues = [];
    private IReadOnlyList<bool>? _lockedStyles;

    private CellCheckWorkbook(CellCheckPackage package, Dictionary<string, string> sheetParts, List<WorkbookDefinedName> names, List<string> sharedStrings)
    {
        _package = package;
        SheetParts = sheetParts;
        Names = names;
        SharedStrings = sharedStrings;
        SheetNames = sheetParts.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
    }

    public static XName Relationship => PackageRelationships + "Relationship";

    /// <summary>Each worksheet's part by its name, the name matched as Excel matches it, ignoring case.</summary>
    public IReadOnlyDictionary<string, string> SheetParts { get; }

    /// <summary>Each worksheet's name by its part.</summary>
    public IReadOnlyDictionary<string, string> SheetNames { get; }

    public IReadOnlyList<WorkbookDefinedName> Names { get; }

    public IReadOnlyList<string> SharedStrings { get; }

    /// <summary>Whether each cell format locks its cell, read as <c>xlsx-edit</c> reads it: a format with no protection setting locks its cell.</summary>
    public IReadOnlyList<bool> LockedStyles => _lockedStyles ??= ReadLockedStyles();

    /// <summary>The workbook, or null when the package has no workbook part the check can read.</summary>
    public static CellCheckWorkbook? Read(CellCheckPackage package)
    {
        XDocument? workbook = package.Xml(WORKBOOK_PART);
        XDocument? relationships = package.Xml(WORKBOOK_RELATIONSHIPS_PART);
        if (workbook?.Root is null || relationships?.Root is null)
        {
            return null;
        }

        Dictionary<string, (string Type, string Part)> targets = new(StringComparer.Ordinal);
        foreach (XElement relationship in relationships.Root.Elements(Relationship))
        {
            if ((string?)relationship.Attribute(ID_ATTRIBUTE) is { } id && (string?)relationship.Attribute(TARGET_ATTRIBUTE) is { } target)
            {
                targets[id] = ((string?)relationship.Attribute(TYPE_ATTRIBUTE) ?? string.Empty, PartOf(target));
            }
        }

        Dictionary<string, string> sheetParts = new(StringComparer.OrdinalIgnoreCase);
        List<string> sheetOrder = [];
        foreach (XElement sheet in workbook.Root.Descendants(SpreadsheetMl + "sheet"))
        {
            string name = (string?)sheet.Attribute(NAME_ATTRIBUTE) ?? string.Empty;
            sheetOrder.Add(name);
            if ((string?)sheet.Attribute(_officeRelationships + "id") is { } id
                && targets.TryGetValue(id, out (string Type, string Part) target)
                && target.Type.EndsWith(WORKSHEET_TYPE, StringComparison.OrdinalIgnoreCase)
                && package.Has(target.Part))
            {
                sheetParts[name] = target.Part;
            }
        }

        List<WorkbookDefinedName> names = [];
        foreach (XElement defined in workbook.Root.Descendants(SpreadsheetMl + "definedName"))
        {
            string? scope = int.TryParse((string?)defined.Attribute(LOCAL_SHEET_ATTRIBUTE), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                && index < sheetOrder.Count
                    ? sheetOrder[index]
                    : null;
            names.Add(new WorkbookDefinedName((string?)defined.Attribute(NAME_ATTRIBUTE) ?? string.Empty, scope, defined.Value.Trim()));
        }

        string? stringsPart = targets.Values.FirstOrDefault(target => target.Type.EndsWith(SHARED_STRINGS_TYPE, StringComparison.OrdinalIgnoreCase)).Part;
        List<string> strings = [];
        if (stringsPart is not null && package.Xml(stringsPart)?.Root is { } stringsRoot)
        {
            strings.AddRange(stringsRoot.Elements(SpreadsheetMl + "si").Select(Text));
        }

        return new CellCheckWorkbook(package, sheetParts, names, strings);
    }

    /// <summary>
    /// The stored value of each cell of a sheet inside a box, for a list validation whose allowed values sit in cells.
    /// The sheet is streamed, so a large sheet costs only the cells the box holds; a sheet that cannot be read gives none.
    /// </summary>
    public IReadOnlyDictionary<CellPosition, string?> SheetValues(string sheet, CellBox box)
    {
        if (_sheetValues.TryGetValue((sheet, box), out IReadOnlyDictionary<CellPosition, string?>? values))
        {
            return values;
        }

        Dictionary<CellPosition, string?> read = [];
        if (SheetParts.TryGetValue(sheet, out string? part))
        {
            try
            {
                using SheetStream stream = SheetStream.Open(_package, part);
                while (stream.NextRow() is { } row)
                {
                    foreach (XElement cell in row.Elements(CellContent.Cell))
                    {
                        if (CellContent.Position(cell) is { } position && box.Contains(position))
                        {
                            read[position] = CellContent.Value(cell, SharedStrings);
                        }
                    }
                }
            }
            catch (SheetUnreadableException)
            {
                read.Clear();
            }
        }

        _sheetValues[(sheet, box)] = read;
        return read;
    }

    /// <summary>Each header cell of each table on the sheet, with the table's name, as <c>xlsx-edit</c> reads them.</summary>
    public IReadOnlyDictionary<CellPosition, string> TableHeaders(string sheetPart)
    {
        Dictionary<CellPosition, string> headers = [];
        foreach (XElement table in Tables(sheetPart))
        {
            if ((string?)table.Attribute(HEADER_ROWS_ATTRIBUTE) == NO_HEADER_ROW || CellBox.Parse((string?)table.Attribute(CellContent.RANGE)) is not { } box)
            {
                continue;
            }

            string name = (string?)table.Attribute(DISPLAY_NAME_ATTRIBUTE) ?? (string?)table.Attribute(NAME_ATTRIBUTE) ?? string.Empty;
            for (int column = box.FirstColumn; column <= box.LastColumn; column++)
            {
                headers[new CellPosition(column, box.FirstRow)] = name;
            }
        }

        return headers;
    }

    /// <summary>The names and display names of every table on the workbook's sheets, which a formula writes before a bracket.</summary>
    public IReadOnlyList<string> TableNames()
    {
        return [.. SheetParts.Values.Distinct(StringComparer.Ordinal).SelectMany(Tables)
            .SelectMany(table => new[] { (string?)table.Attribute(DISPLAY_NAME_ATTRIBUTE), (string?)table.Attribute(NAME_ATTRIBUTE) })
            .OfType<string>()];
    }

    private IEnumerable<XElement> Tables(string sheetPart)
    {
        int slash = sheetPart.LastIndexOf('/');
        string folder = slash < 0 ? string.Empty : sheetPart[..slash];
        string relationshipsPart = $"{folder}/{RELATIONSHIPS_FOLDER}{sheetPart[(slash + 1)..]}{RELATIONSHIPS_SUFFIX}";
        if (_package.Xml(relationshipsPart)?.Root is not { } relationships)
        {
            yield break;
        }

        foreach (XElement relationship in relationships.Elements(Relationship))
        {
            if (((string?)relationship.Attribute(TYPE_ATTRIBUTE) ?? string.Empty).EndsWith(TABLE_TYPE, StringComparison.Ordinal)
                && (string?)relationship.Attribute(TARGET_MODE_ATTRIBUTE) != EXTERNAL_MODE
                && Resolve(folder, (string?)relationship.Attribute(TARGET_ATTRIBUTE) ?? string.Empty) is { } tablePart
                && _package.Xml(tablePart)?.Root is { } table)
            {
                yield return table;
            }
        }
    }

    /// <summary>The text of a shared or inline string, its phonetic guide left out.</summary>
    public static string Text(XElement stringItem)
    {
        return string.Concat(stringItem.Descendants(SpreadsheetMl + "t")
            .Where(text => text.Parent?.Name != SpreadsheetMl + "rPh")
            .Select(text => text.Value));
    }

    private List<bool> ReadLockedStyles()
    {
        List<bool> locked = [];
        if (_package.Xml(STYLES_PART)?.Root is not { } styles)
        {
            return locked;
        }

        List<XElement> named = [.. styles.Element(SpreadsheetMl + "cellStyleXfs")?.Elements(SpreadsheetMl + "xf") ?? []];
        foreach (XElement format in styles.Element(SpreadsheetMl + "cellXfs")?.Elements(SpreadsheetMl + "xf") ?? [])
        {
            bool? own = Locked(format);
            if (own is null
                && int.TryParse((string?)format.Attribute(STYLE_PARENT_ATTRIBUTE) ?? FIRST_NAMED_STYLE, NumberStyles.None, CultureInfo.InvariantCulture, out int parent)
                && parent < named.Count)
            {
                own = Locked(named[parent]);
            }

            locked.Add(own ?? true);
        }

        return locked;
    }

    private static bool? Locked(XElement format)
    {
        return (string?)format.Element(SpreadsheetMl + "protection")?.Attribute(LOCKED_ATTRIBUTE) is { } value ? !_falseValues.Contains(value) : null;
    }

    private static string PartOf(string target)
    {
        return target.StartsWith('/') ? target.TrimStart('/') : PART_FOLDER + target;
    }

    /// <summary>A relationship's target as a part name, resolved against the folder of the part that holds it; null when it climbs out of the package.</summary>
    private static string? Resolve(string folder, string target)
    {
        if (target.StartsWith('/'))
        {
            return target.TrimStart('/');
        }

        List<string> segments = [.. folder.Split('/', StringSplitOptions.RemoveEmptyEntries)];
        foreach (string segment in target.Split('/'))
        {
            if (segment == PARENT_SEGMENT)
            {
                if (segments.Count == 0)
                {
                    return null;
                }

                segments.RemoveAt(segments.Count - 1);
            }
            else if (segment.Length > 0 && segment != CURRENT_SEGMENT)
            {
                segments.Add(segment);
            }
        }

        return string.Join('/', segments);
    }
}
