using System.Text.RegularExpressions;
using IniaAi.Core.Workflows.Annotations.Quantities;

namespace IniaAi.Core.Workflows.Annotations;

/// <summary>
/// Whether a sentence names the row of a workbook that a label heads: it holds the label's short form
/// in capitals, such as DSCR in "Debt service cover (DSCR)", or every word of the label that is not
/// filler. A false finding costs a paid round, so one missing word counts as no.
/// </summary>
internal static partial class RowLabelWording
{
    private const string ONE = "1 ";
    private const char PLURAL = 's';

    private static readonly HashSet<string> _filler = new(StringComparer.OrdinalIgnoreCase) { "the", "and", "for", "per", "year", "total", "base", "case" };

    /// <summary>Words that say only that a label heads a percentage. The percent sign says it already: "tax at 20%" is the tax rate.</summary>
    private static readonly HashSet<string> _percentageNouns = new(StringComparer.OrdinalIgnoreCase) { "rate", "ratio", "percentage", "percent" };

    public static bool IsNamedIn(string sentence, string label)
    {
        return AreSaidIn(sentence, label, WordsOf(label));
    }

    /// <summary>For the label of a percentage: true when the clause holds every word of it but the ones that only say it is a percentage, such as "tax" for "Tax rate".</summary>
    public static bool IsNamedByItsSubject(string clause, string label)
    {
        return AreSaidIn(clause, label, [.. WordsOf(label).Where(static word => !_percentageNouns.Contains(word))]);
    }

    private static List<string> WordsOf(string label)
    {
        return [.. WordRegex().Matches(label).Select(static word => word.Value).Where(static word => !_filler.Contains(word) && !IsCurrency(word))];
    }

    private static bool AreSaidIn(string sentence, string label, List<string> words)
    {
        if (words.Count == 0)
        {
            return false;
        }

        HashSet<string> said = new(WordRegex().Matches(sentence).Select(static word => Singular(word.Value)), StringComparer.OrdinalIgnoreCase);
        return words.TrueForAll(word => said.Contains(Singular(word)))
            || (label.Any(char.IsLower) && words.Exists(word => word.All(char.IsUpper) && said.Contains(word)));
    }

    private static string Singular(string word)
    {
        return word.TrimEnd(PLURAL);
    }

    private static bool IsCurrency(string word)
    {
        return word.All(char.IsUpper) && UnitExtractor.TryExtractSingle(ONE + word) is { Kind: UnitKind.Currency };
    }

    [GeneratedRegex(@"\p{L}{3,}")]
    private static partial Regex WordRegex();
}
