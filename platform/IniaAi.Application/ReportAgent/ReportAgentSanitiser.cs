using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.Footnotes;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Inia's text made safe to show: an answer now, a proposal's explanation later. A rendered link
/// or image can carry report content to another host with no click, and the documents Inia reads
/// are written by the counterparty. The text is parsed as Markdown, as a renderer reads it: every
/// link keeps only its words; images, autolinks, raw HTML tags and link definitions go, and an
/// HTML block keeps its words. Web addresses and data URIs left in plain text go too, and
/// invisible characters before any of it. Last, every <c>[</c>, <c>]</c>, <c>&lt;</c> and
/// <c>!</c> outside code gets a backslash, so what is returned holds no link,
/// image, autolink or HTML however it was spelled or nested, and reads the same.
/// </summary>
public static partial class ReportAgentSanitiser
{
    /// <summary>A bound on the work for one text; the final escape, not the passes, keeps it safe.</summary>
    private const int MAX_PASSES = 4;

    /// <summary>
    /// What opens a link, an image, an autolink or HTML. A <c>&gt;</c> opens nothing on its own,
    /// and escaping it would turn every quoted line into plain text.
    /// </summary>
    private const string STRUCTURAL = "[]<!";

    private static readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder()
        .UsePreciseSourceLocation()
        .UseAutoLinks()
        .UseFootnotes()
        .Build();

    public static string Sanitise(string text)
    {
        string clean = Visible(text).Trim();
        for (int pass = 0; pass < MAX_PASSES; pass++)
        {
            string next = WithoutRemoteContent(clean);
            if (next == clean)
            {
                break;
            }

            clean = next;
        }

        return Escaped(clean);
    }

    /// <summary>One pass: every character of a node a renderer would turn into a fetch or a link is dropped.</summary>
    private static string WithoutRemoteContent(string text)
    {
        bool[] dropped = new bool[text.Length];
        foreach (MarkdownObject node in Markdown.Parse(text, _pipeline).Descendants())
        {
            switch (node)
            {
                case FootnoteLinkReferenceDefinition:
                    break;
                case LinkInline { IsImage: true } or LinkInline { IsAutoLink: true } or AutolinkInline or HtmlInline or LinkReferenceDefinition:
                    Mark(dropped, node.Span);
                    break;
                case HtmlBlock block:
                    MarkMatches(dropped, text, block.Span, HtmlTag());
                    break;
                case LinkInline link:
                    KeepOnlyTheWords(dropped, link);
                    break;
                case LiteralInline literal:
                    MarkMatches(dropped, text, literal.Span, Address());
                    break;
                default:
                    break;
            }
        }

        var builder = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            if (!dropped[index])
            {
                _ = builder.Append(text[index]);
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// The text with a backslash before every structural character outside code spans and code
    /// blocks that has none yet. The text is not edited after this parse.
    /// </summary>
    private static string Escaped(string text)
    {
        bool[] code = new bool[text.Length];
        foreach (MarkdownObject node in Markdown.Parse(text, _pipeline).Descendants())
        {
            if (node is CodeInline or CodeBlock)
            {
                Mark(code, node.Span);
            }
        }

        var builder = new StringBuilder(text.Length + 16);
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (!code[index] && character == '\\' && index + 1 < text.Length && IsEscapable(text[index + 1]))
            {
                _ = builder.Append(character).Append(text[index + 1]);
                index++;
                continue;
            }

            if (!code[index] && STRUCTURAL.Contains(character, StringComparison.Ordinal))
            {
                _ = builder.Append('\\');
            }

            _ = builder.Append(character);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Text of a sanitised answer as Inia wrote it: each backslash before an ASCII punctuation
    /// character dropped, as a renderer drops it. For matching a quote against a page, never for display.
    /// </summary>
    public static string Unescaped(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] == '\\' && index + 1 < text.Length && IsEscapable(text[index + 1]))
            {
                index++;
            }

            _ = builder.Append(text[index]);
        }

        return builder.ToString();
    }

    /// <summary>An ASCII punctuation character, which a backslash before it makes literal.</summary>
    private static bool IsEscapable(char character)
    {
        return char.IsAscii(character) && (char.IsPunctuation(character) || char.IsSymbol(character));
    }

    /// <summary>A link's own syntax and address go; the words of its label stay.</summary>
    private static void KeepOnlyTheWords(bool[] dropped, LinkInline link)
    {
        if (link.FirstChild is not Inline first || link.LastChild is not Inline last || first.Span.IsEmpty || last.Span.IsEmpty)
        {
            Mark(dropped, link.Span);
            return;
        }

        Mark(dropped, new SourceSpan(link.Span.Start, first.Span.Start - 1));
        Mark(dropped, new SourceSpan(last.Span.End + 1, link.Span.End));
    }

    private static void MarkMatches(bool[] marks, string text, SourceSpan span, Regex pattern)
    {
        if (span.IsEmpty || span.Start < 0 || span.End >= text.Length)
        {
            return;
        }

        foreach (Match match in pattern.Matches(text.Substring(span.Start, span.Length)))
        {
            Mark(marks, new SourceSpan(span.Start + match.Index, span.Start + match.Index + match.Length - 1));
        }
    }

    private static void Mark(bool[] marks, SourceSpan span)
    {
        for (int index = Math.Max(0, span.Start); index <= Math.Min(marks.Length - 1, span.End); index++)
        {
            marks[index] = true;
        }
    }

    /// <summary>
    /// The text without format characters (zero-width, joiners, direction overrides, tags) and
    /// controls other than line breaks and tabs.
    /// </summary>
    private static string Visible(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            bool hidden = category is UnicodeCategory.Format or UnicodeCategory.PrivateUse
                || (category == UnicodeCategory.Control && rune.Value is not ('\n' or '\r' or '\t'));
            if (!hidden)
            {
                _ = builder.Append(rune);
            }
        }

        return builder.ToString();
    }

    /// <summary>A web address, with a scheme, as <c>www.</c> or protocol-relative (<c>//host</c>), or a data URI.</summary>
    [GeneratedRegex(@"\b(https?|ftp|file|mailto|javascript|data):\S+|\bwww\.\S+|(?<![\w/:])//[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+\S*", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    /// <summary>An HTML comment, processing instruction, declaration, CDATA section or tag: what an HTML block loses, keeping its words.</summary>
    [GeneratedRegex(@"<!--[\s\S]*?-->|<\?[\s\S]*?\?>|<![\s\S]*?>|</?[A-Za-z][^>]*>")]
    private static partial Regex HtmlTag();
}
