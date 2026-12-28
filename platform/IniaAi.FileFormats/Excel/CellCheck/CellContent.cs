using System.Globalization;
using System.Xml.Linq;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>Reads a cell element of a worksheet part: its reference, its stored value and its formula.</summary>
internal static class CellContent
{
    public const string REFERENCE = "r";
    public const string TYPE = "t";
    public const string STYLE = "s";
    public const string SHARED_INDEX = "si";
    public const string RANGE = "ref";
    public const string SHARED_TYPE = "shared";

    private const string SHARED_STRING_TYPE = "s";
    private const string INLINE_STRING_TYPE = "inlineStr";
    private const string BOOLEAN_TYPE = "b";
    private const string TRUE_STORED = "1";
    private const string TRUE_TEXT = "TRUE";
    private const string FALSE_TEXT = "FALSE";

    public static XName Cell => CellCheckWorkbook.SpreadsheetMl + "c";

    public static XName Formula => CellCheckWorkbook.SpreadsheetMl + "f";

    public static XName StoredValue => CellCheckWorkbook.SpreadsheetMl + "v";

    public static XName InlineString => CellCheckWorkbook.SpreadsheetMl + "is";

    public static CellPosition? Position(XElement cell)
    {
        return CellPosition.Parse((string?)cell.Attribute(REFERENCE));
    }

    /// <summary>The text the cell stores: a string's text, TRUE or FALSE, a number or an error as written; null when it stores none.</summary>
    public static string? Value(XElement cell, IReadOnlyList<string> sharedStrings)
    {
        string? type = (string?)cell.Attribute(TYPE);
        if (type == INLINE_STRING_TYPE)
        {
            return cell.Element(InlineString) is { } inline ? CellCheckWorkbook.Text(inline) : null;
        }

        if (cell.Element(StoredValue) is not { } stored)
        {
            return null;
        }

        if (type == SHARED_STRING_TYPE)
        {
            return int.TryParse(stored.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index < sharedStrings.Count
                ? sharedStrings[index]
                : stored.Value;
        }

        if (type == BOOLEAN_TYPE)
        {
            return stored.Value == TRUE_STORED ? TRUE_TEXT : FALSE_TEXT;
        }

        return stored.Value;
    }
}

/// <summary>Compares two XML elements by what they mean: names, attribute values in any order, and content.</summary>
internal static class XmlEquality
{
    public static bool Same(XElement? first, XElement? second)
    {
        if (first is null || second is null)
        {
            return first is null && second is null;
        }

        if (first.Name != second.Name || !SameAttributes(first, second))
        {
            return false;
        }

        List<XElement> firstChildren = [.. first.Elements()];
        List<XElement> secondChildren = [.. second.Elements()];
        if (firstChildren.Count == 0 && secondChildren.Count == 0)
        {
            return first.Value == second.Value;
        }

        return SameSequence(firstChildren, secondChildren) && OwnText(first) == OwnText(second);
    }

    public static bool SameSequence(IReadOnlyList<XElement> first, IReadOnlyList<XElement> second)
    {
        return first.Count == second.Count && first.Zip(second).All(pair => Same(pair.First, pair.Second));
    }

    public static bool SameAttributes(XElement first, XElement second, params string[] ignored)
    {
        Dictionary<XName, string> firstAttributes = Attributes(first, ignored);
        Dictionary<XName, string> secondAttributes = Attributes(second, ignored);
        return firstAttributes.Count == secondAttributes.Count
            && firstAttributes.All(pair => secondAttributes.TryGetValue(pair.Key, out string? value) && value == pair.Value);
    }

    private static Dictionary<XName, string> Attributes(XElement element, string[] ignored)
    {
        return element.Attributes()
            .Where(attribute => !attribute.IsNamespaceDeclaration && !(attribute.Name.Namespace == XNamespace.None && ignored.Contains(attribute.Name.LocalName)))
            .ToDictionary(attribute => attribute.Name, attribute => attribute.Value);
    }

    private static string OwnText(XElement element)
    {
        return string.Concat(element.Nodes().OfType<XText>().Select(text => text.Value)).Trim();
    }
}
