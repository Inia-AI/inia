using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The links a renderer would make of a paragraph's text, for <see cref="ReportHtml.Problems"/>. The
/// web app renders a paragraph with marked, and an export renders it with Markdig, and the two do
/// not agree on every text: marked links a bare email address, reads a table cell before a code
/// span, and takes off a paragraph's outer <c>&lt;p&gt;</c> first. So the text is parsed with
/// Markdig, and the forms marked reads are looked for beside it, wherever they stand, code included.
/// A reference such as <c>[1]</c> or <c>[1][2]</c> is a link only when the text defines it, so the
/// definition is what is found and a bracketed reference on its own is not.
/// </summary>
internal static partial class ReportLinks
{
    public const string DEFINITION = "a Markdown link definition";

    /// <summary>The longest run read as an address. A longer one counts as a link, because Markdig reads it again from each mark in it.</summary>
    private const int MAX_DESTINATION = 2_000;

    private const string LINK = "a Markdown link";
    private const string IMAGE = "a Markdown image";
    private const string AUTOLINK = "a web address";
    private const string WEB = "web";
    private const string LABEL = "label";
    private const string ADDRESS_END = ".,;:!?)'\"";

    /// <summary>Without footnotes: neither renderer has them, so <c>[^1]: word</c> is a definition to both.</summary>
    private static readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder()
        .UsePreciseSourceLocation()
        .UsePipeTables()
        .UseAutoLinks()
        .Build();

    /// <summary>
    /// Each Markdown link, image, autolink and link definition in <paramref name="text"/>, by the
    /// index it starts at, one for an index.
    /// </summary>
    /// <exception cref="ArgumentException">The text nests deeper than the Markdown parser reads.</exception>
    public static IReadOnlyDictionary<int, string> InMarkdown(string text)
    {
        var found = new Dictionary<int, string>();
        AddInlineLinks(text, found);

        AddDefinitions(text, 0, found);
        AddParsed(text, 0, found);
        if (OuterParagraph(text) is (int start, int length))
        {
            string unwrapped = text.Substring(start, length);
            AddDefinitions(unwrapped, start, found);
            AddParsed(unwrapped, start, found);
        }

        return found;
    }

    /// <summary><paramref name="text"/> without the one <c>&lt;p&gt;</c> around it, as the web app reads it.</summary>
    public static string WithoutOuterParagraph(string text)
    {
        return OuterParagraph(text) is (int start, int length) ? text.Substring(start, length) : text;
    }

    /// <summary>Where the words stand in a text that is one <c>&lt;p&gt;</c>, which the web app takes off before it reads the rest as Markdown; null for any other text.</summary>
    private static (int Start, int Length)? OuterParagraph(string text)
    {
        int start = OuterParagraphStartRegex().Match(text).Length;
        if (start == 0)
        {
            return null;
        }

        Match next = ParagraphTagRegex().Match(text, start);
        return next.Success && next.Value[1] == '/' && string.IsNullOrWhiteSpace(text[(next.Index + next.Length)..])
            ? (start, next.Index - start)
            : null;
    }

    /// <summary>
    /// Each address in <paramref name="text"/> that a renderer links, or a browser would follow, with
    /// no Markdown around it. <see cref="ReportAddress.IsWeb"/> is an address with a web scheme or
    /// <c>www.</c>; the others are an email address, <c>mailto:</c>, <c>tel:</c> and <c>//host</c>.
    /// </summary>
    public static IEnumerable<ReportAddress> Addresses(string text)
    {
        return AddressRegex().Matches(text).Select(static match =>
            new ReportAddress(match.Index, match.Value.TrimEnd(ADDRESS_END.ToCharArray()), match.Groups[WEB].Success));
    }

    /// <summary>
    /// A <c>](</c> closes an inline link's label whatever the label holds: brackets, line breaks or a
    /// table cell's edge. The link starts at the bracket that opened it. What follows must be able to
    /// be an address (<see cref="MayBeDestination"/>), so <c>[3](see note)</c> is text.
    /// </summary>
    public static void AddInlineLinks(string text, Dictionary<int, string> found)
    {
        var open = new Stack<int>();
        int opener = -1;
        var last = new DestinationScan(0, -1, false);
        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] == '[')
            {
                open.Push(index);
                continue;
            }

            if (text[index] != ']')
            {
                continue;
            }

            if (open.TryPop(out int popped))
            {
                opener = popped;
            }

            if (opener >= 0 && index + 1 < text.Length && text[index + 1] == '(' && MayBeDestination(text, index + 2, ref last))
            {
                bool image = opener > 0 && text[opener - 1] == '!';
                _ = found.TryAdd(image ? opener - 1 : opener, image ? IMAGE : LINK);
            }
        }
    }

    /// <summary>
    /// Whether the text after a <c>](</c> can be a link's address: one run without spaces, then the
    /// closing bracket or a title. Where the renderers could disagree the answer is yes. A start inside
    /// the run that <paramref name="last"/> read has the same end and so the same answer, which keeps
    /// the scan linear when a run holds many of these marks.
    /// </summary>
    private static bool MayBeDestination(string text, int index, ref DestinationScan last)
    {
        int position = SkipSpace(text, index);
        if (position > index && position < text.Length && text[position] is '"' or '\'' or '(')
        {
            // marked reads a title with no address before it as a link to nowhere.
            return true;
        }

        if (position >= last.Start && position <= last.End)
        {
            return last.MayBe;
        }

        last = ScanDestination(text, position);
        return last.MayBe;
    }

    private static DestinationScan ScanDestination(string text, int position)
    {
        int end = position;
        while (end < text.Length && text[end] > ' ' && text[end] != '\u007F')
        {
            if (text[end] is ')' or '<' || end - position > MAX_DESTINATION)
            {
                return new DestinationScan(position, end, true);
            }

            end++;
        }

        int next = SkipSpace(text, end);
        return new DestinationScan(position, end, next < text.Length && text[next] is ')' or '"' or '\'' or '(');
    }

    /// <summary>The next index past spaces and control characters, and past the quote marks that open a line.</summary>
    private static int SkipSpace(string text, int index)
    {
        bool lineStart = false;
        while (index < text.Length && (char.IsWhiteSpace(text[index]) || char.IsControl(text[index]) || (lineStart && text[index] == '>')))
        {
            lineStart = lineStart || text[index] is '\n' or '\r';
            index++;
        }

        return index;
    }

    private static void AddDefinitions(string text, int offset, Dictionary<int, string> found)
    {
        foreach (Match definition in DefinitionRegex().Matches(text))
        {
            _ = found.TryAdd(offset + definition.Groups[LABEL].Index, DEFINITION);
        }
    }

    private static void AddParsed(string text, int offset, Dictionary<int, string> found)
    {
        foreach (MarkdownObject node in Markdown.Parse(text, _pipeline).Descendants())
        {
            string? what = node switch
            {
                LinkReferenceDefinition => DEFINITION,
                LinkInline { Reference: not null } => null,
                LinkInline { IsAutoLink: true } or AutolinkInline => IsAddress(text, node.Span) ? null : AUTOLINK,
                LinkInline link => link.IsImage ? IMAGE : LINK,
                _ => null,
            };
            if (what is not null)
            {
                _ = found.TryAdd(offset + Math.Max(0, node.Span.Start), what);
            }
        }
    }

    /// <summary>Whether the autolink's text holds an address that <see cref="Addresses"/> finds already.</summary>
    private static bool IsAddress(string text, SourceSpan span)
    {
        return span.Start >= 0 && span.End < text.Length && AddressRegex().IsMatch(text.Substring(span.Start, span.Length));
    }

    /// <summary>
    /// A link definition at the start of a line, behind any space, quote or list marks: a label, a colon, an
    /// address that may stand on the next line, where a <c>&gt;</c> is a quote mark or the address's own, then the line's end, or spaces and a title. A note of
    /// two words or more, such as <c>[1]: Audited accounts</c>, is none. A title's closing mark counts at
    /// a line's end even behind a backslash, because marked may read it so. Every run is atomic, so a scan
    /// stays linear.
    /// </summary>
    [GeneratedRegex(
        """(?<![^\r\n])(?>(?:[^\S\r\n]|>|[-*+](?=[ \t])|[0-9]{1,9}[.)](?=[ \t]))*)(?<label>\[)(?>(?:\\.|[^\[\]\\])+)\]:(?>[^\S\r\n]*)(?:(?>(?:(?:\r\n|\r|\n)[^\S\r\n]*)?)|(?>(?:(?:\r\n|\r|\n)(?:[^\S\r\n]|>)*)?))(?:(?>[^\s<]\S*)|(?<=>)(?>\S+)|(?<=>[^\S\r\n]*)|<[^\r\n]*>)(?:(?>[ \t]*)(?![^\r\n])|(?>[ \t]+)(?:"(?>(?:[^"]|(?<=\\)"(?![ \t]*(?![^\r\n])))*)"|'(?>(?:[^']|(?<=\\)'(?![ \t]*(?![^\r\n])))*)'|\((?>(?:[^()]|(?<=\\)[()](?![ \t]*(?![^\r\n])))*)\))(?>[ \t]*)(?![^\r\n]))""",
        RegexOptions.Singleline)]
    private static partial Regex DefinitionRegex();

    /// <summary>
    /// An address outside Markdown. A web address may start inside a word, as marked reads it; an
    /// email address starts where its run of characters starts, so a scan stays linear.
    /// </summary>
    [GeneratedRegex(
        @"(?<web>(?:(?:https?|ftp)://|www\.)[^\s<]*)|mailto:[^\s<]*|(?-i:tel:)\+?[0-9][^\s<]*|(?<![A-Za-z0-9._+-])[A-Za-z0-9._+-]+@[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]*[A-Za-z0-9])+|(?<![\w/:])//[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+[^\s<]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddressRegex();

    [GeneratedRegex(@"^\s*<p>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OuterParagraphStartRegex();

    [GeneratedRegex(@"</?p\b>?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParagraphTagRegex();
}

/// <summary>One run of characters read as a link's address.</summary>
/// <param name="Start">Where the run starts.</param>
/// <param name="End">The character that ended the reading.</param>
/// <param name="MayBe">Whether an address that starts in the run can be a link's.</param>
internal readonly record struct DestinationScan(int Start, int End, bool MayBe);

/// <param name="Index">Where the address starts in the text.</param>
/// <param name="Value">The address, without the punctuation that follows it.</param>
/// <param name="IsWeb">Whether it has a web scheme or starts with <c>www.</c></param>
internal readonly record struct ReportAddress(int Index, string Value, bool IsWeb);
