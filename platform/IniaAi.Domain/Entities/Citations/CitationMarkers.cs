using System.Text.RegularExpressions;

namespace IniaAi.Domain.Entities.Citations;

/// <summary>
/// A numerical citation is shown through its <c>&lt;fact id="…"&gt;</c> marker in the text, so a
/// numerical citation whose marker is not in the text is dropped. A broad citation has no marker
/// and is always kept.
/// </summary>
public static partial class CitationMarkers
{
    /// <summary>
    /// The citations of <paramref name="citations"/> that <paramref name="content"/> still shows;
    /// <paramref name="onDropped"/> hears the id of each one dropped.
    /// </summary>
    public static List<Citation> KeepShownIn(List<Citation> citations, string? content, Action<string>? onDropped = null)
    {
        if (citations.Count == 0)
        {
            return citations;
        }

        HashSet<string> markedIds = string.IsNullOrEmpty(content)
            ? []
            : [.. FactIdRegex().Matches(content).Select(match => match.Groups[1].Value)];
        var kept = new List<Citation>(citations.Count);
        foreach (Citation citation in citations)
        {
            if (!citation.IsNumerical || markedIds.Contains(citation.Id))
            {
                kept.Add(citation);
            }
            else
            {
                onDropped?.Invoke(citation.Id);
            }
        }

        return kept;
    }

    [GeneratedRegex(@"<fact\s+id=""([^""]+)"">")]
    private static partial Regex FactIdRegex();
}
