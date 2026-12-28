using System.Text.RegularExpressions;
using IniaAi.Core.Workflows.Annotations.Quantities;

namespace IniaAi.Core.Workflows.Annotations;

/// <summary>
/// Whether the words around an amount with no currency, "412.6 million", say that it is money in a
/// given currency. A false finding costs a paid round, so a doubt counts as no: a word for money must
/// stand beside the amount, and nothing there may name what is counted or another currency.
/// </summary>
internal static partial class MoneyWording
{
    private const int WINDOW_CHARS = 80;
    private const string ONE_BEFORE = "1 ";
    private const string ONE_AFTER = " 1";

    /// <param name="start">Where the amount starts in <paramref name="text"/>.</param>
    /// <param name="end">Where it ends.</param>
    /// <param name="currency">The currency code it must be in.</param>
    public static bool SaysMoneyIn(string text, int start, int end, string? currency)
    {
        string before = LastClauseRegex().Match(text[Math.Max(0, start - WINDOW_CHARS)..start]).Value;
        string after = FirstClauseRegex().Match(text[end..Math.Min(text.Length, end + WINDOW_CHARS)]).Value;
        return (MoneyRegex().IsMatch(before) || MoneyRegex().IsMatch(after))
            && !CountedRegex().IsMatch(before)
            && !CountedRegex().IsMatch(after)
            && !CountedNextRegex().IsMatch(after)
            && !UnknownSignRegex().IsMatch(before)
            && CurrencyRegex().Matches(before).Concat(CurrencyRegex().Matches(after)).All(word => IsOrIsNoCurrency(word, currency));
    }

    /// <summary>True for the currency itself, and for three capitals that are no currency's code, such as "LLC".</summary>
    private static bool IsOrIsNoCurrency(Match word, string? currency)
    {
        Quantity? stated = UnitExtractor.TryExtractSingle(word.Value + ONE_AFTER) ?? UnitExtractor.TryExtractSingle(ONE_BEFORE + word.Value);
        return stated is { Kind: UnitKind.Currency }
            ? string.Equals(stated.Subtype, currency, StringComparison.Ordinal)
            : word.Groups["code"].Success;
    }

    [GeneratedRegex(@"(?:(?!\.\s)[^;!?])*$", RegexOptions.RightToLeft)]
    private static partial Regex LastClauseRegex();

    [GeneratedRegex(@"^(?:(?![.,:]\s)[^;!?])*")]
    private static partial Regex FirstClauseRegex();

    [GeneratedRegex(@"\b(?:assets?|capital|equity|nav|aum|liabilit(?:y|ies)|debts?|borrowings?|loans?|deposits?|cash|liquidity|funding|revenues?|income|earnings|ebitda|sales|turnover|profits?|loss(?:es)?|costs?|expenses?|fees?|charges?|provisions?|reserves?|dividends?|distributions?|redemptions?|subscriptions?|inflows?|outflows?|proceeds|receivables?|payables?|commitments?|collateral|exposures?|balances?|value|worth)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MoneyRegex();

    [GeneratedRegex(@"\b(?:shares|units?|vehicles?|passengers?|proved|proven|accounts|customers|clients|users|members|subscribers|people|employees|staff|holders|policies|contracts|trades|transactions|orders|barrels|tonnes|tons|ounces|number|count|headcount|population|volumes?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CountedRegex();

    /// <summary>A word right after an amount that names what it counts: any word but those that carry the sentence on.</summary>
    [GeneratedRegex(@"^\s+(?!(?:of|in|at|as|and|or|for|from|to|on|by|against|under|over|with|is|was|were|are|will|would|than|that|which|compared|versus|vs|after|before|during|net|gross|up|down|more|less|higher|lower)\b)\p{L}", RegexOptions.IgnoreCase)]
    private static partial Regex CountedNextRegex();

    /// <summary>A short word right before an amount that is no common one, such as "RMB", "Rs." or "Kč": a currency this engine may not know.</summary>
    [GeneratedRegex(@"(?<!\p{L})(?!(?:of|to|at|by|in|is|was|are|and|or|the|a|an|for|its|our|but|than|per|nav|aum|now|yet|had|has)\W)\p{L}{1,3}\.?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex UnknownSignRegex();

    /// <summary>A currency's sign, code or name, a dollar with the country before it: "Canadian dollars" is another currency than "dollars".</summary>
    [GeneratedRegex(@"\p{Sc}|(?<code>\b[A-Z]{3}\b)|\b(?:[A-Z][a-z]+\s+)?(?i:dollars?)\b|\b(?i:euros?|pounds?|sterling|yen|yuan|renminbi|won|rupees?|rupiah|ringgit|baht|francs?|kron(?:a|or|e|er)|koruna|zloty|forint|rubles?|roubles?|rand|reais|pesos?|liras?|dirhams?|riyals?|dinars?|shekels?)\b")]
    private static partial Regex CurrencyRegex();
}
