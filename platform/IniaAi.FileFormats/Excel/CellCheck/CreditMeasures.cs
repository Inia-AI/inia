using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>
/// The measures a credit decision usually turns on, told by the words a workbook labels them with, in
/// English, French or Arabic. They only choose which results are shown first; every result is
/// listed under its own label whether it is one of them or not.
/// </summary>
internal static partial class CreditMeasures
{
    /// <summary>The place of a label's measure, 0 for the first kind to show; null when it names none.</summary>
    public static int? Rank(string label)
    {
        string plain = Plain(label);
        if (Cover().IsMatch(plain))
        {
            return Bound().IsMatch(plain) ? 1 : 0;
        }

        if (Covenant().IsMatch(plain) && !Cost().IsMatch(plain))
        {
            return 1;
        }

        if (Leverage().IsMatch(plain))
        {
            return 2;
        }

        if (Liquidity().IsMatch(plain))
        {
            return 3;
        }

        return Verdict().IsMatch(plain) ? 4 : null;
    }

    /// <summary>
    /// The label without case, accents or underscores, so a key such as <c>min_dscr</c> reads as words.
    /// An Arabic letter loses its hamza the same way, so the patterns below are written without one.
    /// </summary>
    private static string Plain(string label)
    {
        var plain = new StringBuilder(label.Length);
        foreach (char character in label.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                _ = plain.Append(character == '_' ? ' ' : char.ToLowerInvariant(character));
            }
        }

        return plain.ToString();
    }

    [GeneratedRegex(@"\b(?:dscr|icr|fccr|llcr|plcr|rcsd)\b|\b(?:debt[ -]service|interest|fixed[ -]charge|loan[ -]life|project[ -]life)s? cover|couverture d(?:u service|e la dette|es interets|es charges)|تغطية (?:خدمة )?(?:الدين|الديون|الفوايد)", RegexOptions.CultureInvariant)]
    private static partial Regex Cover();

    [GeneratedRegex(@"\b(?:covenants?|headroom)\b|تعهد", RegexOptions.CultureInvariant)]
    private static partial Regex Covenant();

    /// <summary>What a cover ratio is held against, such as its covenant, and not the ratio itself.</summary>
    [GeneratedRegex(@"\b(?:covenants?|headroom|thresholds?|required|seuil)\b|تعهد", RegexOptions.CultureInvariant)]
    private static partial Regex Bound();

    [GeneratedRegex(@"\b(?:fees?|costs?|expenses?|waivers?|frais)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Cost();

    [GeneratedRegex(@"\b(?:leverage|gearing|ltv|levier)\b|\bloan[ -]to[ -]value\b|\b(?:debt|dette)(?: nette)? ?(?:/|to|sur) ?(?:ebitda|ebe|equity|capital|assets|fonds propres)|taux d'endettement|الرافعة المالية|الدين الى", RegexOptions.CultureInvariant)]
    private static partial Regex Leverage();

    [GeneratedRegex(@"\b(?:current|quick|cash|liquidity) ratio\b|ratio de liquidite|نسبة (?:التداول|السيولة)", RegexOptions.CultureInvariant)]
    private static partial Regex Liquidity();

    [GeneratedRegex(@"\b(?:(?:credit|final|overall|risk|internal) (?:rating|score|grade)|rating|probability of default)\b|note (?:finale|de credit)|التصنيف", RegexOptions.CultureInvariant)]
    private static partial Regex Verdict();
}
