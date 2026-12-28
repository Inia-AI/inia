using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>
/// Reads the list validations of a sheet as <c>xlsx-edit</c> reads them: in <c>dataValidations</c> and in the
/// <c>x14</c> extension, with a list written inline, as a range, or as a defined name that refers to a range. A list
/// written any other way (OFFSET, INDIRECT) is not read, and its cell gets no finding.
/// </summary>
internal static class ListValidation
{
    private const string LIST_TYPE = "list";
    private const string TYPE_ATTRIBUTE = "type";
    private const string RANGE_ATTRIBUTE = "sqref";
    private const string QUOTE = "\"";
    private const string DOUBLED_QUOTE = "\"\"";
    private const int MAX_LISTED_VALUES = 50;
    private const string DATA_VALIDATION = "dataValidation";
    private const string FIRST_FORMULA = "formula1";
    private const string SHEET = "sheet";
    private const string FIRST_COLUMN = "c1";
    private const string FIRST_ROW = "r1";
    private const string LAST_COLUMN = "c2";
    private const string LAST_ROW = "r2";

    private static readonly XNamespace _x14 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main";
    private static readonly XNamespace _excelMain = "http://schemas.microsoft.com/office/excel/2006/main";

    private static readonly Regex _rangeSource = new(
        @"^(?:(?<sheet>'(?:[^']|'')+'|[^'!]+)!)?\$?(?<c1>[A-Za-z]{1,3})\$?(?<r1>[0-9]+)(?::\$?(?<c2>[A-Za-z]{1,3})\$?(?<r2>[0-9]+))?$",
        RegexOptions.CultureInvariant);

    /// <summary>The cell's allowed values when the value is not one of them; null when it is, or when the cell has no list the check can read.</summary>
    /// <param name="sheetElements">The children of the worksheet's root other than its rows.</param>
    public static IReadOnlyList<string>? AllowedValuesIfOutside(IReadOnlyList<XElement> sheetElements, string sheet, CellPosition cell, string value, CellCheckWorkbook workbook)
    {
        foreach ((string ranges, string source) in Lists(sheetElements))
        {
            if (!ranges.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(range => CellBox.Parse(range) is { } box && box.Contains(cell)))
            {
                continue;
            }

            List<string>? allowed = Read(source.Trim(), sheet, workbook);
            if (allowed is null)
            {
                return null;
            }

            string comparable = Comparable(value);
            return allowed.Any(item => Comparable(item) == comparable) ? null : [.. allowed.Take(MAX_LISTED_VALUES)];
        }

        return null;
    }

    private static IEnumerable<(string Ranges, string Source)> Lists(IReadOnlyList<XElement> sheetElements)
    {
        foreach (XElement validation in sheetElements.DescendantsAndSelf(CellCheckWorkbook.SpreadsheetMl + DATA_VALIDATION))
        {
            if ((string?)validation.Attribute(TYPE_ATTRIBUTE) == LIST_TYPE && (string?)validation.Attribute(RANGE_ATTRIBUTE) is { } ranges
                && validation.Element(CellCheckWorkbook.SpreadsheetMl + FIRST_FORMULA) is { } source)
            {
                yield return (ranges, source.Value);
            }
        }

        foreach (XElement validation in sheetElements.DescendantsAndSelf(_x14 + DATA_VALIDATION))
        {
            if ((string?)validation.Attribute(TYPE_ATTRIBUTE) == LIST_TYPE && validation.Element(_excelMain + RANGE_ATTRIBUTE) is { } ranges
                && validation.Element(_x14 + FIRST_FORMULA)?.Element(_excelMain + "f") is { } source)
            {
                yield return (ranges.Value, source.Value);
            }
        }
    }

    private static List<string>? Read(string source, string ownSheet, CellCheckWorkbook workbook)
    {
        if (source.Length > 1 && source.StartsWith(QUOTE, StringComparison.Ordinal) && source.EndsWith(QUOTE, StringComparison.Ordinal))
        {
            return [.. source[1..^1].Replace(DOUBLED_QUOTE, QUOTE, StringComparison.Ordinal).Split(',').Select(item => item.Trim())];
        }

        source = source.TrimStart('=');
        WorkbookDefinedName? named = workbook.Names.FirstOrDefault(name => string.Equals(name.Name, source, StringComparison.OrdinalIgnoreCase)
                && string.Equals(name.Sheet, ownSheet, StringComparison.OrdinalIgnoreCase))
            ?? workbook.Names.FirstOrDefault(name => string.Equals(name.Name, source, StringComparison.OrdinalIgnoreCase) && name.Sheet is null);
        Match match = _rangeSource.Match(named?.Formula ?? source);
        if (!match.Success)
        {
            return null;
        }

        string sheet = match.Groups[SHEET].Success ? SheetCell.Unquote(match.Groups[SHEET].Value) : ownSheet;
        string span = match.Groups[FIRST_COLUMN].Value + match.Groups[FIRST_ROW].Value
            + (match.Groups[LAST_COLUMN].Success ? ":" + match.Groups[LAST_COLUMN].Value + match.Groups[LAST_ROW].Value : string.Empty);
        if (!workbook.SheetParts.ContainsKey(sheet) || CellBox.Parse(span) is not { } box)
        {
            return null;
        }

        return [.. workbook.SheetValues(sheet, box)
            .Where(pair => !string.IsNullOrEmpty(pair.Value))
            .OrderBy(pair => pair.Key.Row)
            .ThenBy(pair => pair.Key.Column)
            .Select(pair => pair.Value!)];
    }

    private static string Comparable(string value)
    {
        string text = value.Trim();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            ? number.ToString("R", CultureInfo.InvariantCulture)
            : text.ToUpperInvariant();
    }
}
