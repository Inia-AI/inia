using System.Text.RegularExpressions;

namespace IniaAi.Core.Workflows.Annotations;

/// <summary>
/// The figures a change of text replaces, and whether another text still states one, read by the
/// citations engine's own matcher: <see cref="NumericalDataExtractor"/> reads the figures and
/// <see cref="FigureFinder"/> finds them, so "$412.6m" is found as "$412.6 million" and "about 18%"
/// is not 18.4%. Only the same amount counts, never a rounding the matcher would accept, so a small
/// correction such as $412.6m to $412.5m still replaces the figure. Only a figure dressed as one
/// counts (<see cref="ProducingBlockCitations.IsDressedFigure"/>), and not a date: a bare number, a
/// year or a date says nothing on its own, and a report repeats its dates everywhere. A table cell
/// is the one exception: its unit is often in the column's heading, so a cell that is a bare number
/// states a precise enough figure whose number is written the same, its unit not read.
/// </summary>
public static partial class ReplacedFigures
{
    private const char MINUS = '-';
    private const char MINUS_SIGN = '−';
    private const char OPEN_PARENTHESIS = '(';
    private const string GROUP_SEPARATOR = ",";
    private const char DECIMAL_POINT = '.';

    /// <summary>The fewest significant digits a whole-number figure needs before a bare table cell may state it.</summary>
    public const int MIN_BARE_SIGNIFICANT_DIGITS = 3;

    /// <summary>Each figure <paramref name="oldText"/> states that <paramref name="newText"/> does not, once, in text order.</summary>
    public static IReadOnlyList<string> Between(string oldText, string newText)
    {
        List<Fact> figures = FiguresIn(oldText);
        if (figures.Count == 0)
        {
            return [];
        }

        var kept = new FigureFinder(newText);
        return [.. figures.Where(figure => !StatesTheSameAmount(kept, figure)).Select(static figure => figure.Value)];
    }

    /// <summary>The first of <paramref name="figures"/> that <paramref name="text"/> states, or null when it states none.</summary>
    public static string? FirstStatedIn(string text, IReadOnlyList<string> figures)
    {
        if (figures.Count == 0 || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var finder = new FigureFinder(text);
        return figures.FirstOrDefault(figure => StatesTheSameAmount(finder, new Fact(figure) { IsNumerical = true }));
    }

    /// <summary>
    /// The first of <paramref name="figures"/> that a table cell states: as a text does, or, when
    /// the cell is a bare number such as "18.4" or "(1,204.5)", as the same number written to the
    /// same precision, its unit not read. A bare cell is matched only for a figure precise enough
    /// to tell apart from a count or a note number: one with a decimal part or at least
    /// <see cref="MIN_BARE_SIGNIFICANT_DIGITS"/> significant digits, so "5%" never matches a cell "5"
    /// and "2.0x" never matches "2".
    /// </summary>
    public static string? FirstStatedInCell(string cell, IReadOnlyList<string> figures)
    {
        if (FirstStatedIn(cell, figures) is string stated)
        {
            return stated;
        }

        return BareCellRegex().Match(cell) is { Success: true } bare
            ? figures.FirstOrDefault(figure => NumberOf(figure) is (string digits, bool negative)
                && IsPreciseEnough(digits)
                && string.Equals(digits, Digits(bare.Groups["number"].Value), StringComparison.Ordinal)
                && negative == (bare.Groups["sign"].Success || bare.Groups["open"].Success))
            : null;
    }

    private static bool StatesTheSameAmount(FigureFinder finder, Fact figure)
    {
        (int index, _, bool isRounded) = finder.Locate(figure);
        return index >= 0 && !isRounded;
    }

    /// <summary>The figure's number as written, without group separators, and whether it is negative.</summary>
    private static (string Digits, bool Negative)? NumberOf(string figure)
    {
        Match number = NumberRegex().Match(figure);
        if (!number.Success)
        {
            return null;
        }

        string before = figure[..number.Index];
        bool negative = before.Contains(MINUS, StringComparison.Ordinal)
            || before.Contains(MINUS_SIGN, StringComparison.Ordinal)
            || before.Contains(OPEN_PARENTHESIS, StringComparison.Ordinal);
        return (Digits(number.Value), negative);
    }

    private static string Digits(string number)
    {
        return number.Replace(GROUP_SEPARATOR, string.Empty, StringComparison.Ordinal);
    }

    private static bool IsPreciseEnough(string digits)
    {
        return digits.Contains(DECIMAL_POINT, StringComparison.Ordinal)
            || digits.TrimStart('0').Length >= MIN_BARE_SIGNIFICANT_DIGITS;
    }

    private static List<Fact> FiguresIn(string text)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. NumericalDataExtractor.Extract(text)
            .Where(seen.Add)
            .Select(static value => new Fact(value) { IsNumerical = true })
            .Where(static figure => ProducingBlockCitations.IsDressedFigure(figure) && !DateEquivalence.IsDate(figure.Value))];
    }

    [GeneratedRegex(@"\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"^\s*(?:(?<open>\()\s*(?<number>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)\s*\)|(?<sign>[-−])?(?<number>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?))\s*$")]
    private static partial Regex BareCellRegex();
}
