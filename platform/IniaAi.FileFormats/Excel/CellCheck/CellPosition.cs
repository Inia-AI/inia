using System.Globalization;
using System.Text.RegularExpressions;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>A cell's column and row, both from 1, read from and written as A1 notation.</summary>
internal readonly record struct CellPosition(int Column, int Row)
{
    private const int MAX_COLUMN = 16384;
    private const int MAX_ROW = 1048576;
    private const int LETTERS = 26;
    private const int MAX_LETTERS = 3;
    private const int MAX_DIGITS = 7;
    private const char DOLLAR = '$';

    public string Name => Letters(Column) + Row.ToString(CultureInfo.InvariantCulture);

    /// <summary>The cell an A1 reference names, with or without dollar signs; null when it names none. Read by hand, as every cell of a sheet passes through it.</summary>
    public static CellPosition? Parse(string? reference)
    {
        ReadOnlySpan<char> text = reference;
        int index = 0;
        if (index < text.Length && text[index] == DOLLAR)
        {
            index++;
        }

        int column = 0;
        int letters = 0;
        while (index < text.Length && char.IsAsciiLetter(text[index]) && letters < MAX_LETTERS)
        {
            column = (column * LETTERS) + (char.ToUpperInvariant(text[index]) - 'A' + 1);
            index++;
            letters++;
        }

        if (index < text.Length && text[index] == DOLLAR)
        {
            index++;
        }

        int row = 0;
        int digits = 0;
        while (index < text.Length && char.IsAsciiDigit(text[index]) && digits < MAX_DIGITS)
        {
            row = (row * 10) + (text[index] - '0');
            index++;
            digits++;
        }

        if (letters == 0 || digits == 0 || index != text.Length || column > MAX_COLUMN || row < 1 || row > MAX_ROW)
        {
            return null;
        }

        return new CellPosition(column, row);
    }

    public static int ColumnOf(string letters)
    {
        int column = 0;
        foreach (char letter in letters.ToUpperInvariant())
        {
            column = (column * LETTERS) + (letter - 'A' + 1);
        }

        return column;
    }

    /// <summary>The letters of a column; none for a column before A, as a shared formula moved past the edge gives.</summary>
    public static string Letters(int column)
    {
        string letters = string.Empty;
        while (column > 0)
        {
            int remainder = (column - 1) % LETTERS;
            letters = (char)('A' + remainder) + letters;
            column = (column - 1) / LETTERS;
        }

        return letters;
    }
}

/// <summary>A rectangle of cells, such as a sheet's dimension or a validation's range.</summary>
internal readonly record struct CellBox(int FirstColumn, int FirstRow, int LastColumn, int LastRow)
{
    public static CellBox? Parse(string? span)
    {
        string[] ends = (span ?? string.Empty).Split(':');
        if (ends.Length > 2 || CellPosition.Parse(ends[0]) is not { } first)
        {
            return null;
        }

        CellPosition? last = ends.Length == 2 ? CellPosition.Parse(ends[1]) : first;
        if (last is not { } end)
        {
            return null;
        }

        return new CellBox(
            Math.Min(first.Column, end.Column),
            Math.Min(first.Row, end.Row),
            Math.Max(first.Column, end.Column),
            Math.Max(first.Row, end.Row));
    }

    public static CellBox Of(CellPosition cell)
    {
        return new CellBox(cell.Column, cell.Row, cell.Column, cell.Row);
    }

    public bool Contains(CellPosition cell)
    {
        return cell.Column >= FirstColumn && cell.Column <= LastColumn && cell.Row >= FirstRow && cell.Row <= LastRow;
    }

    public bool Contains(CellBox other)
    {
        return other.FirstColumn >= FirstColumn && other.LastColumn <= LastColumn && other.FirstRow >= FirstRow && other.LastRow <= LastRow;
    }

    public CellBox Union(CellBox other)
    {
        return new CellBox(
            Math.Min(FirstColumn, other.FirstColumn),
            Math.Min(FirstRow, other.FirstRow),
            Math.Max(LastColumn, other.LastColumn),
            Math.Max(LastRow, other.LastRow));
    }

    public string Span()
    {
        CellPosition first = new(FirstColumn, FirstRow);
        CellPosition last = new(LastColumn, LastRow);
        return first == last ? first.Name : $"{first.Name}:{last.Name}";
    }
}

/// <summary>How the check writes and reads a cell with its sheet: <c>Sheet1!A1</c>, or <c>'Sheet name'!A1</c>.</summary>
internal static class SheetCell
{
    private const char QUOTE = '\'';
    private const string DOUBLED_QUOTE = "''";

    private static readonly Regex _plainSheetName = new(@"^[A-Za-z_][A-Za-z0-9_.]*$", RegexOptions.CultureInvariant);

    public static string Name(string sheet, CellPosition cell)
    {
        string qualifier = _plainSheetName.IsMatch(sheet) && CellPosition.Parse(sheet) is null
            ? sheet
            : QUOTE + sheet.Replace(QUOTE.ToString(), DOUBLED_QUOTE, StringComparison.Ordinal) + QUOTE;
        return $"{qualifier}!{cell.Name}";
    }

    public static (string Sheet, CellPosition Cell)? Parse(string text)
    {
        int bang = text.LastIndexOf('!');
        if (bang <= 0 || CellPosition.Parse(text[(bang + 1)..].Trim()) is not { } cell)
        {
            return null;
        }

        return (Unquote(text[..bang].Trim()), cell);
    }

    public static string Unquote(string sheet)
    {
        return sheet.Length > 1 && sheet[0] == QUOTE && sheet[^1] == QUOTE
            ? sheet[1..^1].Replace(DOUBLED_QUOTE, QUOTE.ToString(), StringComparison.Ordinal)
            : sheet;
    }
}
