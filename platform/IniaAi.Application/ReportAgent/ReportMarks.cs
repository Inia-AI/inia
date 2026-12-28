using System.Globalization;
using System.Text.RegularExpressions;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// How many Markdown marks a proposal may hold, for <see cref="ReportHtml.Problems"/>. The Markdown
/// parser goes back over what it has read at some marks, so its time grows with the square of their
/// number, and each group of marks that does this has its own limit. Round brackets do not, so they
/// have none. A table bar is slow only together with the others, so its limit leaves room for a table
/// three times as large as any a run has stored.
/// </summary>
internal static partial class ReportMarks
{
    private const int MAX_OPEN_MARKS = 3_000;
    private const int MAX_TABLE_BARS = 10_000;
    private const int MAX_ADDRESS_STARTS = 1_000;

    private static readonly (string Name, int Limit, Func<string, int> Count)[] _kinds =
    [
        ("asterisks, underscores, tildes and opening square brackets", MAX_OPEN_MARKS, static text => text.Count(static character => character is '*' or '_' or '~' or '[')),
        ("table bars", MAX_TABLE_BARS, static text => text.Count(static character => character == '|')),
        ("starts of an address such as \"tel:\"", MAX_ADDRESS_STARTS, static text => AddressStartRegex().Count(text)),
    ];

    /// <summary>
    /// The first kind of mark that <paramref name="text"/> holds more of than its limit and more of
    /// than <paramref name="current"/>, the paragraph's text before the change, in words; null when
    /// there is none. A mark inside a tag's attribute does not count.
    /// </summary>
    public static string? AddedOverALimit(string text, string? current)
    {
        string read = AttributedTagRegex().Replace(text, string.Empty);
        string? readBefore = null;
        foreach ((string name, int limit, Func<string, int> count) in _kinds)
        {
            int marks = count(read);
            if (marks <= limit)
            {
                continue;
            }

            readBefore ??= AttributedTagRegex().Replace(current ?? string.Empty, string.Empty);
            if (marks > count(readBefore))
            {
                return string.Create(CultureInfo.InvariantCulture, $"more than {limit:N0} {name}");
            }
        }

        return null;
    }

    /// <summary>
    /// A tag whose attributes the Markdown parser surely reads as part of the tag. In any other, such
    /// as one behind a backslash, the parser may read the marks as text, so they count.
    /// </summary>
    [GeneratedRegex(@"(?<!\\)<[a-zA-Z][a-zA-Z0-9-]*(?>(?:[ ]+[a-zA-Z][a-zA-Z0-9-]*=""[^""<>`\\\r\n]*"")+)[ ]*/?>")]
    private static partial Regex AttributedTagRegex();

    [GeneratedRegex(@"(?<![a-z0-9])(?:tel:|mailto:|www\.|https?://|ftp://)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddressStartRegex();
}
