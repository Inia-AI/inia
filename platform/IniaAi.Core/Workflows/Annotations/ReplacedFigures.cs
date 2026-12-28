using System.Globalization;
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
/// Three written forms count here that the citations engine does not read: "4.56 times" is 4.56x, an
/// amount in brackets beside the words it belongs to, "Revenue (USD 515.3m)", is an aside and not an
/// accounting negative, and an amount with no currency, "net assets of 412.6 million", is USD 412.6 million.
/// </summary>
public static partial class ReplacedFigures
{
    private const char MINUS = '-';
    private const string CELL_NUMBER_FORMAT = "G15";
    private const string EXPONENT = "E";
    private const int MIN_CELL_SIGNIFICANT_DIGITS = 4;
    private const int FIRST_YEAR = 1900;
    private const int LAST_YEAR = 2100;
    private const char MINUS_SIGN = '−';
    private const char OPEN_PARENTHESIS = '(';
    private const string GROUP_SEPARATOR = ",";
    private const char DECIMAL_POINT = '.';
    private const int CLAUSE_CHARS = 80;
    private const int UNIT_CHARS = 12;
    private const char PERCENT = '%';
    private const string WHOLE_PERCENT = "100";
    private const string GROUPED_FORMAT = "#,##0";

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

        var kept = new StatedFigures(newText);
        return [.. figures.Where(figure => !kept.State(figure)).Select(static figure => figure.Value)];
    }

    /// <summary>The first of <paramref name="figures"/> that <paramref name="text"/> states, or null when it states none.</summary>
    public static string? FirstStatedIn(string text, IReadOnlyList<string> figures)
    {
        return StatedIn(text, figures).FirstOrDefault();
    }

    /// <summary>Each of <paramref name="figures"/> that <paramref name="text"/> states, in their order.</summary>
    public static IEnumerable<string> StatedIn(string text, IReadOnlyList<string> figures)
    {
        if (figures.Count == 0 || string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var stated = new StatedFigures(text);
        return figures.Where(figure => stated.State(FactOf(figure)));
    }

    /// <summary>The first of <paramref name="figures"/> that a table cell states, as <see cref="StatedInCell"/> reads it, or null when it states none.</summary>
    public static string? FirstStatedInCell(string cell, IReadOnlyList<string> figures)
    {
        return StatedInCell(cell, figures).FirstOrDefault();
    }

    /// <summary>
    /// Each of <paramref name="figures"/> that a table cell states: as a text does, or, when
    /// the cell is a bare number such as "18.4" or "(1,204.5)", as the same number written to the
    /// same precision, its unit not read. A bare cell is matched only for a figure precise enough
    /// to tell apart from a count or a note number: one with a decimal part or at least
    /// <see cref="MIN_BARE_SIGNIFICANT_DIGITS"/> significant digits, so "5%" never matches a cell "5"
    /// and "2.0x" never matches "2".
    /// </summary>
    public static IEnumerable<string> StatedInCell(string cell, IReadOnlyList<string> figures)
    {
        IEnumerable<string> stated = StatedIn(cell, figures);
        return BareCellRegex().Match(cell) is { Success: true } bare
            ? stated.Union(
                figures.Where(figure => NumberOf(figure) is (string digits, bool negative)
                    && IsPreciseEnough(digits)
                    && string.Equals(digits, Digits(bare.Groups["number"].Value), StringComparison.Ordinal)
                    && negative == (bare.Groups["sign"].Success || bare.Groups["open"].Success)),
                StringComparer.Ordinal)
            : stated;
    }

    /// <summary>
    /// True when <paramref name="figure"/> and <paramref name="other"/> are one figure written two
    /// ways, such as "$412.6m" and "$412.6 million". A bare number has no unit, so it is never the
    /// same as a figure that has one: 1,234.5 may be another amount than 1,234.5%.
    /// </summary>
    public static bool AreTheSame(string figure, string other)
    {
        if (string.Equals(figure, other, StringComparison.Ordinal))
        {
            return true;
        }

        if (IsBare(figure) || IsBare(other))
        {
            return IsBare(figure) && IsBare(other) && NumberOf(figure) == NumberOf(other);
        }

        return FirstStatedIn(figure, [other]) is not null || FirstStatedIn(other, [figure]) is not null;
    }

    /// <summary>
    /// The number a workbook cell's change replaced: its old value, read to the 15 significant digits
    /// a stored double holds (so <c>0.15000000000000002</c> is 0.15), when that number is distinctive
    /// and the new value is not the same number; null otherwise. A cell stores no unit, so only a
    /// number that a sentence is unlikely to state by chance counts: at least four significant digits
    /// once trailing zeros are dropped, and not a whole number from 1900 to 2100, which reads as a
    /// year. So 412618 and 1204.5 count, while 100, 2024 and 0.5 do not. A sentence that writes the
    /// figure formatted, such as $412.6m for 412618, is not matched here: that needs the cell's number
    /// format, once the runtime's final recalculation reports it.
    /// </summary>
    public static string? BareReplaced(string? oldValue, string? newValue)
    {
        if (CellNumber(oldValue) is not string old || !IsDistinctive(old))
        {
            return null;
        }

        return string.Equals(CellNumber(newValue), old, StringComparison.Ordinal) ? null : old;
    }

    /// <summary>
    /// The figure a workbook cell's change replaced, as the cell shows it in its number format, and how
    /// surely another place that writes it means it; null when the change replaces none. A model
    /// calculates in fractions and shows whole numbers, so 4,908,592 is found here while the stored
    /// 4908591.9 is written nowhere. A number with no unit counts alone when it is distinctive, as in
    /// <see cref="BareReplaced"/>. A shorter one with a decimal part, such as 1.12, and a figure with a unit
    /// of fewer than <paramref name="minDigitsWithUnit"/> significant digits, such as 2%, stand for many things, so each needs its context
    /// (<see cref="CellFigureStrength"/>).
    /// </summary>
    public static (string Figure, CellFigureStrength Strength)? ShownReplaced(string? oldShown, string? newShown, int minDigitsWithUnit)
    {
        if (string.IsNullOrWhiteSpace(oldShown))
        {
            return null;
        }

        string old = oldShown.Trim();
        if (BareCellRegex().Match(old) is not { Success: true } bare)
        {
            return Between(old, newShown ?? string.Empty) is [string figure, ..]
                ? (figure, NumberOf(figure) is (string dressed, _) && SignificantDigits(dressed) >= minDigitsWithUnit ? CellFigureStrength.WithItsUnit : CellFigureStrength.NeedsContext)
                : null;
        }

        string digits = Digits(bare.Groups["number"].Value);
        if (newShown is not null && NumberOf(old) == NumberOf(newShown.Trim()))
        {
            return null;
        }

        return IsDistinctive(digits) ? (old, CellFigureStrength.Distinctive)
            : digits.Contains(DECIMAL_POINT, StringComparison.Ordinal) && SignificantDigits(digits) > 0 ? (old, CellFigureStrength.NeedsContext)
            : null;
    }

    /// <summary>True when the figure is a number so long that a place rarely writes it by chance, whatever its unit: at least four significant digits, and no year.</summary>
    public static bool IsDistinctiveNumber(string figure)
    {
        return NumberOf(figure) is (string digits, _) && IsDistinctive(digits);
    }

    /// <summary>The digits a typed number and a replaced figure share when they are one number, without group separators or sign; null when <paramref name="value"/> is no distinctive number.</summary>
    public static string? DistinctiveDigits(string? value)
    {
        string? number = CellNumber(value) ?? (value is null || !BareCellRegex().IsMatch(value) ? null : NumberOf(value)?.Digits);
        return number is not null && IsDistinctive(number) ? Value(number.TrimStart(MINUS)) : null;
    }

    /// <summary>
    /// True when <paramref name="text"/> writes <paramref name="figure"/>, a short one a cell showed, beside the
    /// words of <paramref name="label"/>, the label of that cell's row: "the base case DSCR is 1.12" for
    /// the row "DSCR", and not "Note 1.12".
    /// </summary>
    public static bool IsStatedBesideItsLabel(string text, string figure, string? label)
    {
        return label is not null && ShortStatements(text, figure).Any(place => RowLabelWording.IsNamedIn(Clause(text, place.Index, place.Length, SentenceEndRegex()), label)
            || (figure.Contains(PERCENT, StringComparison.Ordinal) && RowLabelWording.IsNamedByItsSubject(Clause(text, place.Index, place.Length, ClauseEndRegex()), label)));
    }

    /// <summary>
    /// True when <paramref name="text"/> writes <paramref name="figure"/>, a round one with a unit, digit for digit as
    /// the cell shows it, decimals included: 40.0% for a cell that shows 40.0%. Written out so, a
    /// round figure is as precise as 18.4%, while a plain 40% needs its label. 100.0% never counts: it is the total of many a table.
    /// </summary>
    public static bool IsWrittenInFull(string text, string figure)
    {
        return !BareCellRegex().IsMatch(figure)
            && NumberOf(figure) is (string digits, _)
            && digits.Contains(DECIMAL_POINT, StringComparison.Ordinal)
            && Value(digits) != WHOLE_PERCENT
            && digits.Replace(".", string.Empty, StringComparison.Ordinal).TrimStart('0').Length >= MIN_BARE_SIGNIFICANT_DIGITS
            && ShortStatements(text, figure).Any(number => string.Equals(Digits(number.Value), digits, StringComparison.Ordinal));
    }

    /// <summary>True when the two are one figure, closing zeros aside: 1.20 and 1.2, but not 1.2 and 1.2%.</summary>
    public static bool AreTheSameValue(string figure, string other)
    {
        return NumberOf(figure) is (string digits, bool negative)
            && NumberOf(other) is (string otherDigits, bool otherNegative)
            && string.Equals(Value(digits), Value(otherDigits), StringComparison.Ordinal)
            && (IsBare(figure) ? IsBare(other) && negative == otherNegative : AreTheSame(figure, other));
    }

    /// <summary>
    /// True when a person reads the two as one value: one figure, closing zeros aside, such as 12,345 and
    /// 12,345.00, or one number of which only one names a currency, such as 12,345 and $12,345. It decides
    /// what a sentence names, not what a place states.
    /// </summary>
    public static bool ReadAsOneValue(string figure, string other)
    {
        return AreTheSame(figure, other)
            || AreTheSameValue(figure, other)
            || (IsBare(figure) != IsBare(other) && AreTheSameValue(CurrencyRegex().Replace(figure, string.Empty), CurrencyRegex().Replace(other, string.Empty)));
    }

    /// <summary>
    /// <paramref name="figure"/> in the form <paramref name="text"/> writes it, for a person to read: 12,345 where
    /// a cell shows 12,345.00 and the text writes 12,345, and $412.6 million for $412.6m. Null when the text does not write it.
    /// </summary>
    public static string? WrittenIn(string text, string figure)
    {
        string form = Readable(figure);
        if (!IsBare(form))
        {
            return text.Contains(form, StringComparison.Ordinal)
                ? form
                : FiguresIn(text).Select(static stated => stated.Value).FirstOrDefault(stated => AreTheSame(stated, form));
        }

        string number = NumberRegex().Match(form).Value;
        string value = Value(Digits(number));
        return NumberRegex().Matches(text).FirstOrDefault(written => string.Equals(Value(Digits(written.Value)), value, StringComparison.Ordinal)) is { } found
            ? form.Replace(number, Readable(found.Value), StringComparison.Ordinal)
            : null;
    }

    /// <summary>How often <paramref name="text"/> writes the number of <paramref name="figure"/>; a percentage only where the text writes one.</summary>
    public static int CountIn(string text, string figure)
    {
        return NumberOf(figure) is not (string digits, _) ? 0
            : figure.Contains(PERCENT, StringComparison.Ordinal) ? ShortStatements(text, figure).Count()
            : NumberRegex().Matches(text).Count(number => string.Equals(Value(Digits(number.Value)), Value(digits), StringComparison.Ordinal));
    }

    /// <summary>A figure as a person reads it: a long whole part with no separators, as a cell stores it, gets them, so 412618 is 412,618.</summary>
    public static string Readable(string figure)
    {
        return StoredNumberRegex().Replace(figure, static number => decimal.TryParse(number.Value, NumberStyles.None, CultureInfo.InvariantCulture, out decimal whole)
            ? whole.ToString(GROUPED_FORMAT, CultureInfo.InvariantCulture)
            : number.Value);
    }

    /// <summary>
    /// True when <paramref name="text"/> writes <paramref name="figure"/>, a short one a cell showed, and the
    /// figure is precise enough to read in a place that states another replaced figure too: it has a
    /// unit or at least <see cref="MIN_BARE_SIGNIFICANT_DIGITS"/> significant digits.
    /// </summary>
    public static bool IsStatedShort(string text, string figure)
    {
        return (!BareCellRegex().IsMatch(figure) || IsPrecise(figure)) && ShortStatements(text, figure).Any();
    }

    /// <summary>
    /// Each of <paramref name="numbers"/>, all from <see cref="BareReplaced"/> or distinctive ones from
    /// <see cref="ShownReplaced"/>, that <paramref name="text"/> writes as the same number, with or
    /// without group separators, its unit not read.
    /// </summary>
    public static IEnumerable<string> BareStatedIn(string text, IReadOnlyList<string> numbers)
    {
        if (numbers.Count == 0 || string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        HashSet<string> written = NumbersIn(text);
        return numbers.Where(number => NumberOf(number) is (string digits, _) && written.Contains(Value(digits)));
    }

    /// <summary>
    /// <paramref name="text"/> without the places that state one of <paramref name="figures"/>, so a
    /// bare number found in the rest is another statement than those.
    /// </summary>
    public static string Without(string text, IReadOnlyList<string> figures)
    {
        return StatedFigures.Without(text, [.. figures.Select(FactOf)]);
    }

    /// <summary>True when a table cell holds one number and nothing else, such as "18.4" or "(1,204.5)".</summary>
    public static bool IsBareCell(string cell)
    {
        return BareCellRegex().IsMatch(cell);
    }

    /// <summary>The value of every number <paramref name="text"/> writes: its digits without group separators or closing zeros, so 40.0 and 40 are one.</summary>
    public static HashSet<string> NumbersIn(string text)
    {
        return [.. NumberRegex().Matches(text).Select(static number => Value(Digits(number.Value)))];
    }

    /// <summary>Where <paramref name="text"/> writes the number of a short figure with the figure's unit, or, for a bare one, with a decimal part or as a multiple, and no other unit. 40 and 40.0 are one number.</summary>
    private static IEnumerable<Match> ShortStatements(string text, string figure)
    {
        if (NumberOf(figure) is not (string digits, _))
        {
            return [];
        }

        bool bare = BareCellRegex().IsMatch(figure);
        return NumberRegex().Matches(text)
            .Where(number => string.Equals(Value(Digits(number.Value)), Value(digits), StringComparison.Ordinal)
                && (bare
                    ? (number.Value.Contains(DECIMAL_POINT, StringComparison.Ordinal) || MultipleRegex().IsMatch(text[(number.Index + number.Length)..]))
                        && !OtherUnitRegex().IsMatch(text[(number.Index + number.Length)..Math.Min(text.Length, number.Index + number.Length + UNIT_CHARS)])
                    : FirstStatedIn(text[Math.Max(0, number.Index - UNIT_CHARS)..Math.Min(text.Length, number.Index + number.Length + UNIT_CHARS)], [figure]) is not null));
    }

    /// <summary>The words around a number up to the nearest match of <paramref name="ends"/>, at most <see cref="CLAUSE_CHARS"/> on each side.</summary>
    private static string Clause(string text, int start, int length, Regex ends)
    {
        string before = text[Math.Max(0, start - CLAUSE_CHARS)..start];
        int end = start + length;
        string after = text[end..Math.Min(text.Length, end + CLAUSE_CHARS)];
        int from = ends.Matches(before).LastOrDefault() is { } last ? last.Index + last.Length : 0;
        int to = ends.Match(after) is { Success: true } first ? first.Index : after.Length;
        return before[from..] + " " + after[..to];
    }

    private static bool IsBare(string figure)
    {
        return BareCellRegex().IsMatch(figure);
    }

    /// <summary>True when the figure's number has at least <see cref="MIN_BARE_SIGNIFICANT_DIGITS"/> significant digits, trailing zeros dropped: 412.6 and 2,450.0, not 2.5 or 100.</summary>
    internal static bool IsPrecise(string figure)
    {
        return NumberOf(figure) is (string digits, _) && SignificantDigits(digits) >= MIN_BARE_SIGNIFICANT_DIGITS;
    }

    private static Fact FactOf(string figure)
    {
        return new Fact(StatedFigures.WithMultiples(figure)) { IsNumerical = true };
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

    /// <summary>The digits of a number without the zeros that close its decimals: 40 for 40.0, and 1.2 for 1.20.</summary>
    private static string Value(string digits)
    {
        return digits.Contains(DECIMAL_POINT, StringComparison.Ordinal) ? digits.TrimEnd('0').TrimEnd(DECIMAL_POINT) : digits;
    }

    /// <summary>A cell's stored value as a plain number with at most 15 significant digits; null when it is not a plain number.</summary>
    private static string? CellNumber(string? value)
    {
        if (value is null
            || !double.TryParse(value.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out double number)
            || !double.IsFinite(number))
        {
            return null;
        }

        string written = number.ToString(CELL_NUMBER_FORMAT, CultureInfo.InvariantCulture);
        return written.Contains(EXPONENT, StringComparison.Ordinal) ? null : written;
    }

    private static bool IsDistinctive(string number)
    {
        string unsigned = number.TrimStart(MINUS);
        if (!unsigned.Contains(DECIMAL_POINT, StringComparison.Ordinal)
            && int.TryParse(unsigned, NumberStyles.None, CultureInfo.InvariantCulture, out int whole)
            && whole is >= FIRST_YEAR and <= LAST_YEAR)
        {
            return false;
        }

        return SignificantDigits(unsigned) >= MIN_CELL_SIGNIFICANT_DIGITS;
    }

    private static int SignificantDigits(string number)
    {
        return string.Concat(number.Where(char.IsAsciiDigit)).Trim('0').Length;
    }

    private static bool IsPreciseEnough(string digits)
    {
        return digits.Contains(DECIMAL_POINT, StringComparison.Ordinal)
            || digits.TrimStart('0').Length >= MIN_BARE_SIGNIFICANT_DIGITS;
    }

    private static List<Fact> FiguresIn(string text)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. NumericalDataExtractor.Extract(StatedFigures.WithMultiples(text))
            .Where(seen.Add)
            .Select(static value => new Fact(value) { IsNumerical = true })
            .Where(static figure => ProducingBlockCitations.IsDressedFigure(figure) && !DateEquivalence.IsDate(figure.Value))];
    }

    /// <summary>What follows a number that is no plain number or multiple: a percentage, a magnitude, or more of a numbering such as "1.12.3".</summary>
    [GeneratedRegex(@"^(?:\s?(?:%|per\s?cent\b|bps?\b|basis\b|thousand\b|million\b|billion\b|trillion\b|mn?\b|bn\b|k\b)|\.\d)", RegexOptions.IgnoreCase)]
    private static partial Regex OtherUnitRegex();

    [GeneratedRegex(@"(?:\b[A-Z]{1,3})?\p{Sc}|\b[A-Z]{3}\b")]
    private static partial Regex CurrencyRegex();

    [GeneratedRegex(@"[.;!?؟؛]\s")]
    private static partial Regex SentenceEndRegex();

    [GeneratedRegex(@"[.,;:!?؟؛،]\s")]
    private static partial Regex ClauseEndRegex();

    [GeneratedRegex(@"^\s?(?:x\b|×|times\b)", RegexOptions.IgnoreCase)]
    private static partial Regex MultipleRegex();

    [GeneratedRegex(@"(?<![\d.,])\d{4,28}(?![\d,])")]
    private static partial Regex StoredNumberRegex();

    [GeneratedRegex(@"\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"^\s*(?:(?<open>\()\s*(?<number>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)\s*\)|(?<sign>[-−])?(?<number>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?))\s*$")]
    private static partial Regex BareCellRegex();
}

/// <summary>How surely another place that writes a figure a workbook cell showed means that cell's figure.</summary>
public enum CellFigureStrength
{
    /// <summary>A long number, such as 4,908,592: any place that writes it states the figure.</summary>
    Distinctive,

    /// <summary>A figure with a unit and at least two significant digits, such as 18.4% or 4.56x: any place that states it does.</summary>
    WithItsUnit,

    /// <summary>A short figure, such as 1.12, 2% or 40.0%: a place states it only beside the label of the cell's row, or when the place states another replaced figure too, or writes it in full (<see cref="ReplacedFigures.IsWrittenInFull"/>).</summary>
    NeedsContext,
}
