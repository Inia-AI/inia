using System.Text.RegularExpressions;
using IniaAi.Core.Workflows.Annotations.Quantities;

namespace IniaAi.Core.Workflows.Annotations;

/// <summary>
/// Whether a text of a report states a figure as the same amount, for <see cref="ReplacedFigures"/>:
/// as <see cref="FigureFinder"/> finds it, never a rounding, and in three forms a credit report
/// writes that it does not read. A multiple written "4.56 times" is 4.56x. An amount in brackets
/// after the words it belongs to, "Revenue (USD 515.3m)", is an aside as well as an accounting
/// negative, while "the result was (USD 515.3m)" and a cell that is only "(USD 515.3m)" are negative
/// alone. An amount with a magnitude word and no currency, "net assets of
/// 412.6 million", states the currency figure when it has three significant digits and
/// <see cref="MoneyWording"/> reads the words around it as money in that currency.
/// Accepted limits: the same spelling in brackets states the figure whatever its sign, so
/// "(USD 515.3m)" states USD 515.3m, because a report writes one loss as "a loss of USD 515.3m" and as
/// "(USD 515.3m)"; a loss that only a noun states, "Net loss (USD 5.1m)", reads as an aside in any
/// spelling; and a multiple with a group separator, "1,204.5 times", is not read.
/// </summary>
internal sealed partial class StatedFigures(string text)
{
    // A bar, because the engine steps over a bracket or a comma to pair a number with a currency beyond it.
    private const string ASIDE = "| ${amount} |";
    private const string MULTIPLE = "${number}x";

    private readonly Reading[] _readings = [.. Readings(text).Select(static reading => new Reading(reading))];

    /// <summary>
    /// <paramref name="text"/> with each multiple written "4.56 times" as "4.56x". Only a number
    /// with a decimal part is one: "met 4 times" is a count, "2.5 times a year" a frequency and
    /// "oversubscribed 2.5 times" the demand for an offer.
    /// </summary>
    public static string WithMultiples(string text)
    {
        return TimesRegex().Replace(text, MULTIPLE);
    }

    public bool State(Fact figure)
    {
        return _readings.Any(reading => reading.Locate(figure).Index >= 0);
    }

    /// <summary><paramref name="text"/> without the places that state one of <paramref name="figures"/>.</summary>
    public static string Without(string text, IReadOnlyList<Fact> figures)
    {
        text = Strip(WithMultiples(text), figures);
        return Strip(WithoutAsides(text), figures);
    }

    private static string Strip(string text, IReadOnlyList<Fact> figures)
    {
        foreach (Fact figure in figures)
        {
            for ((int index, int length) = new Reading(text).Locate(figure);
                index >= 0 && length > 0;
                (index, length) = new Reading(text).Locate(figure))
            {
                text = text.Remove(index, length).Insert(index, " ");
            }
        }

        return text;
    }

    /// <summary>The text as written, then without the brackets of its asides when it has any.</summary>
    private static IEnumerable<string> Readings(string text)
    {
        string written = WithMultiples(text);
        string withoutAsides = WithoutAsides(written);
        return string.Equals(written, withoutAsides, StringComparison.Ordinal) ? [written] : [written, withoutAsides];
    }

    private static string WithoutAsides(string text)
    {
        return AsideRegex().Replace(text, ASIDE);
    }

    [GeneratedRegex(@"(?<![\d.,]|subscribed\s+|subscribed\s+by\s+)(?<number>\d+\.\d+)\s+times\b(?!\s+(?:an?|per|each|every)\s+(?:day|week|month|quarter|year)\b(?!\s+(?:ago|earlier|before)\b))", RegexOptions.IgnoreCase)]
    private static partial Regex TimesRegex();

    /// <summary>
    /// A bracket that holds one amount, after a word that a figure does not follow as its value:
    /// "Revenue (USD 515.3m)", but not "was (USD 515.3m)" or "USD (515.3) million". The words in it are
    /// short, so a very long word costs no search.
    /// </summary>
    [GeneratedRegex(@"(?<=[\p{L}\d%*_""'”’)]\s+)(?<!\b(?:is|are|was|were|be|been|of|to|from|by|at|and|or|than|[A-Z]{3}(?=\s+\([\d.,]))\s+)\(\s*(?<amount>(?:[A-Z]{2,3}\$?\s?|[$€£¥])?\d[\d,]*(?:\.\d+)?(?:x|\s?%|(?:\s?\p{L}{1,15}){1,2})?)\s*\)")]
    private static partial Regex AsideRegex();

    /// <summary>One way to read a text, its quantities read once for every figure looked up in it.</summary>
    private sealed class Reading(string text)
    {
        private readonly FigureFinder _finder = new(text);

        public (int Index, int Length) Locate(Fact figure)
        {
            (int index, int length, bool isRounded) = _finder.Locate(figure);
            if (index >= 0 && !isRounded)
            {
                return (index, length);
            }

            return figure.Quantity is { Kind: UnitKind.Currency, Multiplier: not 1.0 } claimed
                && ReplacedFigures.IsPrecise(figure.Value)
                && UnitExtractor.Extract(_finder.Text).FirstOrDefault(quantity => IsWithoutItsCurrency(quantity, claimed)) is { } stated
                ? (stated.Start, stated.End - stated.Start)
                : (-1, 0);
        }

        private bool IsWithoutItsCurrency(Quantity stated, Quantity claimed)
        {
            return stated.Kind is UnitKind.Plain
                && stated.Multiplier == claimed.Multiplier
                && QuantityMatcher.Equivalent(claimed, stated with { Kind = claimed.Kind, Subtype = claimed.Subtype }, QuantityMatcher.SAME_AMOUNT_RELATIVE_ERROR)
                && MoneyWording.SaysMoneyIn(_finder.Text, stated.Start, stated.End, claimed.Subtype);
        }
    }
}
