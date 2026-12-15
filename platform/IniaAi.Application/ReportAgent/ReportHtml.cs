using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;
using IniaAi.Common.Text;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The one HTML check of report paragraph text, in two modes. <see cref="Clean"/>, for every write,
/// stores what the web app's report viewer shows: a tag outside the viewer's allowlist becomes text,
/// as the viewer shows it, and the sanitizer drops only what the viewer drops, so no visible
/// character is lost (both apps test the allowlist against <c>report-html-allowlist.json</c>).
/// <see cref="Problems"/>, for text Inia proposes, refuses rather than cleans: it names each link,
/// image, style, other attribute, unknown tag, character reference, Markdown link, web address and
/// invisible character with its position, and never quotes the text. A proposal keeps the
/// direction (<c>dir</c>) and language (<c>lang</c>) marks of right-to-left text.
/// </summary>
public static partial class ReportHtml
{
    /// <summary>The longest text either mode reads, above the longest paragraph any run has stored.</summary>
    public const int MAX_LENGTH = 2_000_000;

    public const string TAG_NOT_ALLOWED = "TAG_NOT_ALLOWED";
    public const string ATTRIBUTE_NOT_ALLOWED = "ATTRIBUTE_NOT_ALLOWED";
    public const string INVISIBLE_CHARACTER = "INVISIBLE_CHARACTER";
    public const string LINK_NOT_ALLOWED = "LINK_NOT_ALLOWED";
    public const string TEXT_TOO_LONG = "TEXT_TOO_LONG";
    public const string TEXT_TOO_DEEP = "TEXT_TOO_DEEP";
    public const string CHARACTER_REFERENCE_NOT_ALLOWED = "CHARACTER_REFERENCE_NOT_ALLOWED";

    /// <summary>The deepest nesting of tags either mode reads; deeper text is refused before it is parsed.</summary>
    public const int MAX_NESTING = 512;

    private const string FACT_TAG = "fact";
    private const string LINK_TAG = "a";
    private const string ID_ATTRIBUTE = "id";
    private const string DIR_ATTRIBUTE = "dir";
    private const string LANG_ATTRIBUTE = "lang";
    private const string STYLE = "style";
    private const string ARIA_ATTRIBUTE_PREFIX = "aria-";
    private const string SRCSET_ATTRIBUTE = "srcset";
    private const string EVENT_ATTRIBUTE_PREFIX = "on";
    private const string INLINE_PICTURE_PREFIX = "data:image/";
    private const string ESCAPED_TAG_START = "&lt;";
    private const string ESCAPED_TAG_END = "&gt;";
    private const string TEL_SCHEME = "tel";
    private const string DATA_SCHEME = "data";
    private const int ZERO_WIDTH_NON_JOINER = 0x200C;
    private const int ZERO_WIDTH_JOINER = 0x200D;
    private const int MAX_PROBLEMS = 20;

    /// <summary>The tags the web app's report renderer keeps (<c>HTML_ALLOWLIST</c> in <c>renderContent.ts</c>).</summary>
    private static readonly string[] _reportTags =
    [
        "p", "div", "br", "hr", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "blockquote", "pre",
        "table", "caption", "colgroup", "col", "thead", "tbody", "tfoot", "tr", "th", "td", "section", "article",
        "header", "footer", "aside", "figure", "figcaption", LINK_TAG, "span", "strong", "em", "b", "i", "u", "s",
        "code", "img", FACT_TAG, "fact_source", "cited-text",
    ];

    private static readonly HashSet<string> _reportTagSet = new(_reportTags, StringComparer.OrdinalIgnoreCase);

    /// <summary>Script-like elements, which go with everything inside them; any other tag outside the allowlist shows as text.</summary>
    private static readonly HashSet<string> _droppedWithContent = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", STYLE, "iframe", "frame", "frameset", "object", "embed", "applet", "template",
        "noscript", "noembed", "noframes", "textarea", "select", "title", "xmp",
    };

    /// <summary>Void elements, which never hold others, whatever their tag ends with.</summary>
    private static readonly HashSet<string> _voidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr",
    };

    /// <summary>The character references a proposal may carry; any other could hide a character.</summary>
    private static readonly HashSet<string> _plainReferences = new(StringComparer.Ordinal) { "&amp;", "&lt;", "&gt;", "&quot;", "&#39;", "&nbsp;" };

    /// <summary>The attributes the report renderer keeps beside HtmlSanitizer's defaults, with every <c>data-*</c> and <c>aria-*</c>.</summary>
    private static readonly string[] _reportAttributes = [ID_ATTRIBUTE, "class", "title", "role", "label", "type", "page-id", "block-id"];

    /// <summary>The tags a proposal may carry; <c>span</c> carries a direction or language mark.</summary>
    private static readonly HashSet<string> _proposalTags = new(StringComparer.Ordinal)
    {
        "p", "strong", "em", "ul", "ol", "li", "table", "thead", "tbody", "tfoot", "tr", "th", "td", "br", "span", FACT_TAG,
    };

    /// <summary>The values of <c>dir</c> a proposal may carry, as a browser reads them, in any case.</summary>
    private static readonly HashSet<string> _directions = new(StringComparer.OrdinalIgnoreCase) { "rtl", "ltr", "auto" };

    private static readonly HashSet<string> _knownTags = new(
        [.. _reportTags, .. _droppedWithContent, "svg", "math", "form", "button", "input", "option", "link", "meta", "base", "html", "body", "head"],
        StringComparer.Ordinal);

    private static readonly HashSet<string> _namedAttributes = new(StringComparer.Ordinal)
    {
        STYLE, "class", "href", "src", SRCSET_ATTRIBUTE, ID_ATTRIBUTE, "title", "width", "height", "align", "colspan", "rowspan", "target", "rel",
    };

    private static readonly HtmlSanitizer _sanitizer = CreateSanitizer();
    private static readonly HtmlParser _positionedParser = new(new HtmlParserOptions { IsKeepingSourceReferences = true });

    /// <summary>What the sanitizer removed during the call running on this thread; its events fire on the calling thread.</summary>
    [ThreadStatic]
    private static int _removals;

    /// <summary>
    /// <paramref name="html"/> as the report viewer shows it. Every tag outside the allowlist becomes
    /// text, as <c>escapeUnknownTags</c> in the web app writes it, and so does a <c>&lt;</c> left open
    /// at the end, so no character the viewer shows is lost. The sanitizer then drops what the viewer
    /// drops: comments, event attributes, <c>srcset</c>, a style that names a resource, an image
    /// address that is neither relative to the app nor an inline <c>data:image/</c> picture, and a
    /// link to an address other than http, https, mailto, tel or a relative one. When it drops
    /// nothing, the escaped text comes back as it is, so Markdown keeps its form. The caller checks
    /// <see cref="MAX_LENGTH"/> and <see cref="MAX_NESTING"/> first.
    /// </summary>
    public static string Clean(string html)
    {
        string escaped = EscapeAnEndingTag(EscapeTagsOutsideTheAllowlist(html));
        _removals = 0;
        string sanitized = _sanitizer.Sanitize(escaped);
        return _removals > 0 || TagStartRegex().Count(sanitized) < TagStartRegex().Count(escaped) ? sanitized : escaped;
    }

    /// <summary>
    /// How deeply the allowlisted tags of <paramref name="html"/> nest once the others are text, read in
    /// one pass, as a browser opens and closes them: a void element never holds others, a trailing
    /// slash on any other tag opens it all the same, and an end tag closes only an element that is
    /// open. Counting stops just past <see cref="MAX_NESTING"/>.
    /// </summary>
    public static int NestingDepth(string html)
    {
        string escaped = EscapeTagsOutsideTheAllowlist(html);
        var open = new List<string>();
        var openCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int deepest = 0;
        int position = 0;
        while ((position = escaped.IndexOf('<', position)) >= 0)
        {
            int nameStart = position + 1;
            bool isEnd = nameStart < escaped.Length && escaped[nameStart] == '/';
            nameStart += isEnd ? 1 : 0;
            if (nameStart >= escaped.Length || !char.IsAsciiLetter(escaped[nameStart]))
            {
                position++;
                continue;
            }

            int nameEnd = nameStart;
            while (nameEnd < escaped.Length && !char.IsWhiteSpace(escaped[nameEnd]) && escaped[nameEnd] is not ('/' or '>'))
            {
                nameEnd++;
            }

            int tagEnd = escaped.IndexOf('>', nameEnd);
            if (tagEnd < 0)
            {
                break;
            }

            string name = escaped[nameStart..nameEnd];
            position = tagEnd + 1;
            if (_voidElements.Contains(name))
            {
                continue;
            }

            if (!isEnd)
            {
                open.Add(name);
                openCounts[name] = openCounts.GetValueOrDefault(name) + 1;
                deepest = Math.Max(deepest, open.Count);
                if (deepest > MAX_NESTING)
                {
                    return deepest;
                }

                continue;
            }

            if (openCounts.GetValueOrDefault(name) == 0)
            {
                continue;
            }

            string closed;
            do
            {
                closed = open[^1];
                open.RemoveAt(open.Count - 1);
                openCounts[closed]--;
            }
            while (!closed.Equals(name, StringComparison.OrdinalIgnoreCase));
        }

        return deepest;
    }

    /// <summary>
    /// Every construct in <paramref name="html"/> that a proposal may not carry, in order, up to
    /// twenty; empty when the text passes. Character references are decoded before the text is read.
    /// </summary>
    public static IReadOnlyList<ReportHtmlProblem> Problems(string html)
    {
        if (html.Length > MAX_LENGTH)
        {
            return [new ReportHtmlProblem(TEXT_TOO_LONG, $"{html.Length} characters, more than {MAX_LENGTH}", 1)];
        }

        if (NestingDepth(html) > MAX_NESTING)
        {
            return [new ReportHtmlProblem(TEXT_TOO_DEEP, $"tags nested more than {MAX_NESTING} deep", 1)];
        }

        var problems = new List<ReportHtmlProblem>();
        AddTagProblems(html, problems);
        AddTextProblems(html, problems);
        return [.. problems.OrderBy(static problem => problem.Character).Take(MAX_PROBLEMS)];
    }

    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer { KeepChildNodes = true, AllowDataAttributes = true };
        sanitizer.AllowedTags.Clear();
        sanitizer.AllowedTags.UnionWith(_reportTags);
        sanitizer.AllowedAttributes.UnionWith(_reportAttributes);
        _ = sanitizer.AllowedAttributes.Remove(STYLE);
        _ = sanitizer.AllowedAttributes.Remove(SRCSET_ATTRIBUTE);
        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.UnionWith([.. LinkAddress.SafeSchemes, TEL_SCHEME, DATA_SCHEME]);
        sanitizer.RemovingTag += static (_, removing) =>
        {
            if (_droppedWithContent.Contains(removing.Tag.LocalName))
            {
                removing.Tag.InnerHtml = string.Empty;
            }

            Removed();
        };
        sanitizer.RemovingAttribute += static (_, removing) =>
        {
            string name = removing.Attribute.LocalName;
            if ((name == STYLE && !CssResources.NamesAResource(removing.Attribute.Value)) || name.StartsWith(ARIA_ATTRIBUTE_PREFIX, StringComparison.Ordinal))
            {
                removing.Cancel = true;
                return;
            }

            Removed();
        };
        sanitizer.RemovingComment += static (_, _) => Removed();
        sanitizer.RemovingStyle += static (_, _) => Removed();
        sanitizer.RemovingAtRule += static (_, _) => Removed();
        sanitizer.RemovingCssClass += static (_, _) => Removed();
        sanitizer.FilterUrl += static (_, url) =>
        {
            bool kept = url.Tag?.LocalName == LINK_TAG ? IsSafeLink(url.OriginalUrl) : IsOwnOrInlinePicture(url.OriginalUrl);
            if (!kept)
            {
                url.SanitizedUrl = null;
            }
        };
        return sanitizer;
    }

    private static void Removed()
    {
        _removals++;
    }

    /// <summary>
    /// Every tag outside the allowlist as text: a whole tag as <c>escapeUnknownTags</c> in the web
    /// app's <c>renderContent.ts</c> writes it, then the <c>&lt;</c> of any tag start that pass could
    /// not read whole, such as one inside another tag's attribute or one longer than its limit, so
    /// the parser never makes an element of it and its text stays visible.
    /// </summary>
    private static string EscapeTagsOutsideTheAllowlist(string html)
    {
        string wholeTags = BoundedTagRegex().Replace(html, static tag =>
        {
            string name = tag.Groups[2].Value;
            return _reportTagSet.Contains(name)
                ? tag.Value
                : $"{ESCAPED_TAG_START}{tag.Groups[1].Value}{name}{tag.Groups[3].Value}{ESCAPED_TAG_END}";
        });
        return TagNameStartRegex().Replace(wholeTags, static start =>
            _reportTagSet.Contains(start.Groups[2].Value) ? start.Value : ESCAPED_TAG_START + start.Value[1..]);
    }

    /// <summary>The text with a tag left open at its end written as text, which the parser would otherwise drop without a word.</summary>
    private static string EscapeAnEndingTag(string html)
    {
        int lastTagStart = html.LastIndexOf('<');
        return lastTagStart > html.LastIndexOf('>') && TagStartRegex().IsMatch(html, lastTagStart)
            ? string.Concat(html.AsSpan(0, lastTagStart), ESCAPED_TAG_START, html.AsSpan(lastTagStart + 1))
            : html;
    }

    private static bool IsSafeLink(string address)
    {
        string compact = LinkAddress.AsBrowserReadsIt(address);
        int schemeEnd = compact.IndexOf(':');
        return LinkAddress.IsSafe(address)
            || (schemeEnd > 0 && compact[..schemeEnd].Equals(TEL_SCHEME, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsOwnOrInlinePicture(string address)
    {
        string compact = LinkAddress.AsBrowserReadsIt(address);
        if (compact.StartsWith(INLINE_PICTURE_PREFIX, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        bool otherHost = compact.Length >= 2 && compact[0] is ('/' or '\\') && compact[1] is ('/' or '\\');
        return compact.Length > 0 && !otherHost && LinkAddress.IsRelative(compact);
    }

    /// <summary>Each element the parser built from a tag in the text, with each attribute but a citation marker's id.</summary>
    private static void AddTagProblems(string html, List<ReportHtmlProblem> problems)
    {
        IDocument document = _positionedParser.ParseDocument(html);
        var elementStarts = new HashSet<int>();
        foreach (IElement element in document.All)
        {
            if (element.SourceReference is not { } source)
            {
                continue;
            }

            int index = source.Position.Index;
            if (index < 0)
            {
                continue;
            }

            _ = elementStarts.Add(index);
            string name = element.LocalName;
            if (!_proposalTags.Contains(name))
            {
                problems.Add(new ReportHtmlProblem(TAG_NOT_ALLOWED, TagWord(name), index + 1));
                continue;
            }

            foreach (IAttr attribute in element.Attributes)
            {
                if (AttributeProblem(name, attribute) is string what)
                {
                    problems.Add(new ReportHtmlProblem(ATTRIBUTE_NOT_ALLOWED, $"{what} on <{name}>", index + 1));
                }
            }
        }

        foreach (Match start in TagStartRegex().Matches(html))
        {
            if (elementStarts.Contains(start.Index) || html[start.Index + 1] == '/')
            {
                continue;
            }

            string what = html[start.Index + 1] is '!' or '?' ? "an HTML comment" : "an unreadable tag";
            problems.Add(new ReportHtmlProblem(TAG_NOT_ALLOWED, what, start.Index + 1));
        }
    }

    /// <summary>Invisible characters, Markdown links and images, and web addresses, read after character references are decoded.</summary>
    private static void AddTextProblems(string html, List<ReportHtmlProblem> problems)
    {
        var plainReferences = new Dictionary<int, string>();
        foreach (Match reference in CharacterReferenceRegex().Matches(html))
        {
            if (_plainReferences.Contains(reference.Value))
            {
                plainReferences[reference.Index] = reference.Value;
            }
            else
            {
                problems.Add(new ReportHtmlProblem(CHARACTER_REFERENCE_NOT_ALLOWED, "a character reference other than &amp; &lt; &gt; &quot; &#39; &nbsp;", reference.Index + 1));
            }
        }

        (string text, List<int> rawIndex) = Decode(html, plainReferences);

        int index = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (IsInvisible(rune))
            {
                problems.Add(new ReportHtmlProblem(INVISIBLE_CHARACTER, $"an invisible character (U+{rune.Value:X4})", rawIndex[index] + 1));
            }

            index += rune.Utf16SequenceLength;
        }

        foreach (Match link in MarkdownLinkRegex().Matches(text))
        {
            string what = link.Value.StartsWith('!') ? "a Markdown image" : "a Markdown link";
            problems.Add(new ReportHtmlProblem(LINK_NOT_ALLOWED, what, rawIndex[link.Index] + 1));
        }

        foreach (Match address in WebAddressRegex().Matches(text))
        {
            problems.Add(new ReportHtmlProblem(LINK_NOT_ALLOWED, "a web address", rawIndex[address.Index] + 1));
        }
    }

    /// <summary>The text with each plain character reference decoded, and for each character the index it came from.</summary>
    private static (string Text, List<int> RawIndex) Decode(string html, Dictionary<int, string> plainReferences)
    {
        var text = new StringBuilder(html.Length);
        var rawIndex = new List<int>(html.Length);
        int position = 0;
        while (position < html.Length)
        {
            if (plainReferences.TryGetValue(position, out string? reference))
            {
                string decoded = WebUtility.HtmlDecode(reference);
                _ = text.Append(decoded);
                rawIndex.AddRange(Enumerable.Repeat(position, decoded.Length));
                position += reference.Length;
                continue;
            }

            _ = text.Append(html[position]);
            rawIndex.Add(position);
            position++;
        }

        return (text.ToString(), rawIndex);
    }

    /// <summary>
    /// A format character, as the screening normalizer reads it (zero-width spaces, byte-order marks,
    /// bidirectional controls, tag characters), but the two joiners that some scripts and emoji
    /// need, and every variation selector.
    /// </summary>
    private static bool IsInvisible(Rune rune)
    {
        int value = rune.Value;
        if (value is ZERO_WIDTH_NON_JOINER or ZERO_WIDTH_JOINER)
        {
            return false;
        }

        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format
            || value is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF);
    }

    private static string TagWord(string name)
    {
        return _knownTags.Contains(name) ? $"<{name}>" : "an unknown tag";
    }

    /// <summary>
    /// What is wrong with an attribute of a proposal tag, or null for a citation marker's id, a
    /// <c>dir</c> of rtl, ltr or auto, or a <c>lang</c> holding a plain language tag.
    /// </summary>
    private static string? AttributeProblem(string tag, IAttr attribute)
    {
        return attribute.LocalName switch
        {
            ID_ATTRIBUTE when tag == FACT_TAG => null,
            DIR_ATTRIBUTE => _directions.Contains(attribute.Value) ? null : "a dir attribute other than rtl, ltr or auto",
            LANG_ATTRIBUTE => LanguageTagRegex().IsMatch(attribute.Value) ? null : "a lang attribute that is not a language tag such as ar or en-GB",
            string name => AttributeWord(name),
        };
    }

    private static string AttributeWord(string name)
    {
        if (name.StartsWith(EVENT_ATTRIBUTE_PREFIX, StringComparison.Ordinal))
        {
            return "an event attribute";
        }

        return _namedAttributes.Contains(name) ? $"a {name} attribute" : "an attribute";
    }

    /// <summary>A <c>&lt;</c> that a browser reads as the start of a tag, an end tag, a comment or a declaration.</summary>
    [GeneratedRegex(@"<[a-zA-Z/!?]")]
    private static partial Regex TagStartRegex();

    /// <summary>
    /// A character reference as a browser decodes it: a numeric one, with or without its <c>;</c>, a
    /// named one with its <c>;</c>, or one of the legacy names the HTML standard decodes without it,
    /// read as a prefix, so <c>&amp;notit</c> holds <c>&amp;not</c> while <c>T&amp;Cs</c> holds none.
    /// </summary>
    [GeneratedRegex(@"&(?:#[0-9]{1,8};?|#[xX][0-9a-fA-F]{1,8};?|[a-zA-Z][a-zA-Z0-9]{1,31};|(?:Aacute|Agrave|Atilde|Ccedil|Eacute|Egrave|Iacute|Igrave|Ntilde|Oacute|Ograve|Oslash|Otilde|Uacute|Ugrave|Yacute|aacute|agrave|atilde|brvbar|ccedil|curren|divide|eacute|egrave|frac12|frac14|frac34|iacute|igrave|iquest|middot|ntilde|oacute|ograve|oslash|otilde|plusmn|uacute|ugrave|yacute|AElig|Acirc|Aring|Ecirc|Icirc|Ocirc|THORN|Ucirc|acirc|acute|aelig|aring|cedil|ecirc|icirc|iexcl|laquo|micro|ocirc|pound|raquo|szlig|thorn|times|ucirc|Auml|COPY|Euml|Iuml|Ouml|QUOT|Uuml|auml|cent|copy|euml|iuml|macr|nbsp|ordf|ordm|ouml|para|quot|sect|sup1|sup2|sup3|uuml|yuml|AMP|ETH|REG|amp|deg|eth|not|reg|shy|uml|yen|GT|LT|gt|lt))")]
    private static partial Regex CharacterReferenceRegex();

    /// <summary>The start of a tag with its name as a browser reads it, up to a space, a slash or a <c>&gt;</c>.</summary>
    [GeneratedRegex(@"<(/?)([a-zA-Z][^\s/>]*)")]
    private static partial Regex TagNameStartRegex();

    /// <summary>A start or end tag read as the web app reads it, with at most 2,000 characters of attributes so a scan stays linear.</summary>
    [GeneratedRegex(@"<(/?)([a-zA-Z][a-zA-Z0-9_-]*)([^>]{0,2000})>")]
    private static partial Regex BoundedTagRegex();

    /// <summary>A plain language tag: a language of two or three letters, then up to three subtags such as a script or a region.</summary>
    [GeneratedRegex(@"^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{1,8}){0,3}\z")]
    private static partial Regex LanguageTagRegex();

    [GeneratedRegex(@"!?\[[^\]\r\n]{0,1000}\]\(")]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"(?:\b(?:https?|ftp)://|\bwww\.)", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddressRegex();
}

/// <summary>
/// One construct a proposal may not carry: its kind, what it is in words that never quote the text,
/// and the position of its first character, counted from 1.
/// </summary>
public sealed record ReportHtmlProblem(string Kind, string What, int Character)
{
    public string Message => $"{Kind}: new text has {What} at character {Character}. Remove it and call again.";
}
