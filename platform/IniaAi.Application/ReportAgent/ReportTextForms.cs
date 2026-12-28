using System.Net;
using System.Text.RegularExpressions;
using IniaAi.Common.Text;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The links of a paragraph's text in each form that something reads after the text is checked: as
/// the web app shows a draft; as <see cref="ReportHtml.Clean"/> stores it; without its fact markers, which
/// the exports read; without the marks that an editor may drop; and as the words the Word and
/// Markdown exports write, where a tag or a backslash inside an address is gone, with each
/// end tag as a line's end and with none, because an export drops those it finds out of place. A tag, a marker or
/// a backslash can split a link in one form and be absent from the next.
/// </summary>
internal sealed partial class ReportTextForms
{
    /// <summary>What stands where an emphasis tag was, when only a mark that shows nothing may join two pieces of text.</summary>
    private const string EMPHASIS_EDGE = "\u0001";

    private readonly List<Form> _forms;

    private ReportTextForms(List<Form> forms)
    {
        _forms = forms;
    }

    /// <exception cref="ArgumentException">The text nests deeper than the Markdown parser reads.</exception>
    public static ReportTextForms Of(string text)
    {
        return Of(text, markdown: true);
    }

    /// <param name="markdown">Whether to look for Markdown links. The text before the change does not need it: only its addresses may stay.</param>
    private static ReportTextForms Of(string text, bool markdown)
    {
        string stored = ReportHtml.Clean(text);
        string exported = MarkdownRenderer.ParagraphForExport(stored);
        string stripped = FactTags.Strip(stored) ?? string.Empty;
        string unmarked = UnseenTagRegex().Replace(stored, string.Empty);
        string escaped = ReportHtml.Escape(text);
        string unwrapped = ReportHtml.Escape(ReportLinks.WithoutOuterParagraph(text));

        // Most texts are the same in several of these forms, and the parse is what takes time.
        Dictionary<string, Form> parsed = new[] { escaped, unwrapped, stored, stripped, unmarked }
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(static form => form, form => Form.Of(form, markdown), StringComparer.Ordinal);
        string words = PrivateUseRegex().Replace(exported, string.Empty);
        return new ReportTextForms(
        [
            parsed[escaped],
            parsed[unwrapped],
            parsed[stored],
            parsed[stripped],
            parsed[unmarked],
            Form.Of(EmphasisTagRegex().Replace(unmarked, string.Empty), markdown: false),
            Form.OfWords(words),
            new Form(HasLink: false, [.. ReportLinks.Addresses(Words(EndTagRegex().Replace(words, string.Empty), string.Empty))]),
            new Form(HasLink: false, [.. LinkTargetRegex().Matches(exported).Select(static match => new ReportAddress(match.Index, match.Groups["address"].Value, IsWeb: false))]),
        ]);
    }

    /// <summary>The forms of the paragraph's text before the change, or null when that text is too long or too deep to read.</summary>
    public static ReportTextForms? OfCurrent(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > ReportHtml.MAX_LENGTH || ReportHtml.NestingDepth(text) > ReportHtml.MAX_NESTING)
        {
            return null;
        }

        try
        {
            return Of(text, markdown: false);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether any form holds a Markdown link or a web address, or another address that the same form
    /// of <paramref name="current"/> does not hold.
    /// </summary>
    public bool AddsALink(ReportTextForms? current)
    {
        for (int index = 0; index < _forms.Count; index++)
        {
            Form form = _forms[index];
            HashSet<string> kept = current is null ? [] : [.. current._forms[index].Addresses.Select(static address => address.Value)];
            if (form.HasLink || form.Addresses.Any(address => address.IsWeb || !kept.Contains(address.Value)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The words of exported HTML: a block's edge is a line break, and an emphasis tag is <paramref name="emphasis"/>.</summary>
    private static string Words(string html, string emphasis)
    {
        string inline = EmphasisTagRegex().Replace(UnseenTagRegex().Replace(html, string.Empty), emphasis);
        return WebUtility.HtmlDecode(TagRegex().Replace(inline, "\n"));
    }

    /// <summary>A tag that shows nothing of its own, so an editor or an export may drop it and keep its text.</summary>
    [GeneratedRegex(@"</?(?:span|fact|a)(?:\s[^>]*)?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnseenTagRegex();

    [GeneratedRegex(@"</?(?:strong|em|b|i|u|s|del|code)(?:\s[^>]*)?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmphasisTagRegex();

    [GeneratedRegex(@"</?[a-zA-Z][^>]*>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"</[a-zA-Z][^>]*>")]
    private static partial Regex EndTagRegex();

    /// <summary>The Markdown export drops some of these characters, and no font shows them alike.</summary>
    [GeneratedRegex(@"\p{Co}")]
    private static partial Regex PrivateUseRegex();

    [GeneratedRegex(@"<a\s[^>]*?\bhref=""(?<address>[^""]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkTargetRegex();

    /// <param name="HasLink">Whether the form holds a Markdown link, image or link definition.</param>
    /// <param name="Addresses">Each address in the form with no Markdown around it.</param>
    private sealed record Form(bool HasLink, List<ReportAddress> Addresses)
    {
        public static Form Of(string text, bool markdown)
        {
            return new Form(markdown && ReportLinks.InMarkdown(text).Count > 0, [.. ReportLinks.Addresses(WebUtility.HtmlDecode(text))]);
        }

        /// <summary>Words hold no Markdown, but an inline link spelled in them comes to life when the paragraph is edited by hand.</summary>
        public static Form OfWords(string html)
        {
            var links = new Dictionary<int, string>();
            ReportLinks.AddInlineLinks(Words(html, EMPHASIS_EDGE), links);
            return new Form(links.Count > 0, [.. ReportLinks.Addresses(Words(html, string.Empty))]);
        }
    }
}
