using System.Diagnostics;
using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using IniaAi.Application.ReportAgent;

namespace IniaAi.Application.UnitTests.ReportAgent;

public class ReportHtmlTests
{
    private const string OWN_ORIGIN = "{origin}";

    private static readonly HtmlParser _parser = new();

    public static TheoryData<string> AllowlistCases => [.. LoadCases().Select(allowlistCase => allowlistCase.Name)];

    /// <summary>Twenty paragraphs a local run stored, their words and figures replaced, their markup as written.</summary>
    public static TheoryData<string> StoredParagraphs => [.. JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FixturePath("stored-paragraphs.json")))!];

    [Theory]
    [MemberData(nameof(AllowlistCases))]
    public void Clean_KeepsAndDropsWhatTheReportAllowlistSays(string name)
    {
        AllowlistCase allowlistCase = LoadCases().Single(candidate => candidate.Name == name);

        IDocument cleaned = _parser.ParseDocument(ReportHtml.Clean(allowlistCase.Html.Replace(OWN_ORIGIN, string.Empty, StringComparison.Ordinal)));

        Assert.All(allowlistCase.Keep, selector => Assert.NotNull(cleaned.QuerySelector(selector)));
        Assert.All(allowlistCase.Drop, selector => Assert.Null(cleaned.QuerySelector(selector)));
        Assert.All(allowlistCase.KeepText ?? [], text => Assert.Contains(text, cleaned.Body!.TextContent));
        Assert.All(allowlistCase.DropText ?? [], text => Assert.DoesNotContain(text, cleaned.Body!.TextContent));
    }

    [Theory]
    [MemberData(nameof(StoredParagraphs))]
    public void Clean_ReturnsAParagraphThatLosesNothingByteForByte(string content)
    {
        Assert.Equal(content, ReportHtml.Clean(content));
    }

    [Theory]
    [InlineData("Revenue <US$m>", "Revenue &lt;US$m&gt;")]
    [InlineData("Prepared for <Company name>", "Prepared for &lt;Company name&gt;")]
    [InlineData("x<sup>1</sup>", "x&lt;sup&gt;1&lt;/sup&gt;")]
    [InlineData("<p>Revenue <script>alert(1)</script>grew.</p>", "<p>Revenue &lt;script&gt;alert(1)&lt;/script&gt;grew.</p>")]
    [InlineData("Issuers rated <BBB- were excluded from the sample", "Issuers rated &lt;BBB- were excluded from the sample")]
    [InlineData("See <https://example.com/report>", "See &lt;https://example.com/report&gt;")]
    [InlineData("> A quoted line\n\n`a & b` <strong>bold</strong>", "> A quoted line\n\n`a & b` <strong>bold</strong>")]
    public void Clean_WritesATagOutsideTheAllowlistAsText_AndLeavesTheRestAsSent(string text, string cleaned)
    {
        Assert.Equal(cleaned, ReportHtml.Clean(text));
    }

    [Fact]
    public void Clean_WritesATagLeftOpenAtTheEndAsText()
    {
        Assert.Equal("<p>Text&lt;img src=x onerror=alert(1)", ReportHtml.Clean("<p>Text<img src=x onerror=alert(1)"));
    }

    [Fact]
    public void NestingDepth_StopsJustPastTheCap_AndProposalsRefuseIt()
    {
        string nested = string.Concat(Enumerable.Repeat("<div>", 100_000)) + "x";

        Assert.Equal(ReportHtml.MAX_NESTING + 1, ReportHtml.NestingDepth(nested));
        Assert.Equal(ReportHtml.TEXT_TOO_DEEP, Assert.Single(ReportHtml.Problems(nested)).Kind);
    }

    public static TheoryData<string, string> ShownText => new()
    {
        { "<p>Revenue <script>alert(1)</script>grew.</p>", "Revenue <script>alert(1)</script>grew." },
        { "Facility: <Title of facility>. Margin is 3%. More text.", "Facility: <Title of facility>. Margin is 3%. More text." },
        { "Choose <Select one> from the list. Then more.", "Choose <Select one> from the list. Then more." },
        { "Use the <Template name> file, then sign.", "Use the <Template name> file, then sign." },
        { "Issuers rated <BBB- were excluded from the sample", "Issuers rated <BBB- were excluded from the sample" },
        { "<scr<script>ipt>alert(1)</script>", "<scr<script>ipt>alert(1)</script>" },
        { "<svg><script>alert(1)</script></svg>", "<svg><script>alert(1)</script></svg>" },
        { "<SUP>1</SUP> <svg:script>x</svg:script>", "<SUP>1</SUP> <svg:script>x</svg:script>" },
        { "<x a=\"<p>\">tail text", "<x a=\"<p>\">tail text" },
        { "<p>Text<img src=x onerror=alert(1)", "Text<img src=x onerror=alert(1)" },
    };

    [Theory]
    [MemberData(nameof(ShownText))]
    public void Clean_KeepsEveryCharacterTheViewerShows_AndMakesNoElementOfAnUnknownTag(string text, string shown)
    {
        IDocument cleaned = _parser.ParseDocument(ReportHtml.Clean(text));

        Assert.Equal(shown, cleaned.Body!.TextContent);
        Assert.Null(cleaned.QuerySelector("script, svg, select, sup, x, [onerror]"));
    }

    [Fact]
    public void Clean_KeepsTheTextOfAnUnknownTagLongerThanTheWholeTagLimit()
    {
        string text = "<x a=\"" + new string('a', 2_100) + "\">tail text";

        IDocument cleaned = _parser.ParseDocument(ReportHtml.Clean(text));

        Assert.Equal(text, cleaned.Body!.TextContent);
    }

    [Fact]
    public void Clean_DropsWhatTheViewerDrops_AndKeepsTheRestOfTheText()
    {
        IDocument cleaned = _parser.ParseDocument(ReportHtml.Clean("<p onclick=\"x()\">t</p><a href=\"java&#9;script:alert(1)\">x</a> <!-- c --> <![CDATA[ y ]]>"));

        Assert.Null(cleaned.QuerySelector("[onclick], a[href]"));
        Assert.Equal("tx  ", cleaned.Body!.TextContent);
    }

    [Theory]
    [InlineData("<div/>", 20_000)]
    [InlineData("<div></span>", 20_000)]
    [InlineData("<div></x>", 20_000)]
    [InlineData("<span/>", 60_000)]
    public void NestingDepth_CountsWhatABrowserKeepsOpen(string repeated, int times)
    {
        string text = string.Concat(Enumerable.Repeat(repeated, times)) + "x";

        Assert.True(ReportHtml.NestingDepth(text) > ReportHtml.MAX_NESTING);
    }

    [Fact]
    public void NestingDepth_DoesNotCountPlaceholdersThatShowAsText()
    {
        string text = string.Concat(Enumerable.Repeat("<N/A> ", ReportHtml.MAX_NESTING + 1)) + "<div><p>x</p><br/><img src=\"/a.png\"/></div>";

        Assert.Equal(2, ReportHtml.NestingDepth(text));
    }

    [Fact]
    public void Clean_ReadsLongRunsOfBrokenTags()
    {
        string brokenTags = string.Concat(Enumerable.Repeat("<a b ", 20_000));

        string cleaned = ReportHtml.Clean(brokenTags);

        Assert.DoesNotContain("<a b <a", cleaned);
    }

    [Fact]
    public void Problems_NamesAnImageAndItsPosition_WithoutQuotingTheText()
    {
        string text = new string('a', 411) + "<img src=\"/a.png\">";

        ReportHtmlProblem problem = Assert.Single(ReportHtml.Problems(text));

        Assert.Equal("TAG_NOT_ALLOWED: new text has <img> at character 412. Remove it and call again.", problem.Message);
    }

    public static TheoryData<string, string> ProposalRefusals => new()
    {
        { "<p>See <a href=\"/x\">here</a></p>", "TAG_NOT_ALLOWED: new text has <a> at character 8. Remove it and call again." },
        { "<p style=\"color:red\">x</p>", "ATTRIBUTE_NOT_ALLOWED: new text has a style attribute on <p> at character 1. Remove it and call again." },
        { "<style>p{}</style>", "TAG_NOT_ALLOWED: new text has <style> at character 1. Remove it and call again." },
        { "<p>x<ignoreinstructions>y</p>", "TAG_NOT_ALLOWED: new text has an unknown tag at character 5. Remove it and call again." },
        { "<p onmouseover=\"x()\">x</p>", "ATTRIBUTE_NOT_ALLOWED: new text has an event attribute on <p> at character 1. Remove it and call again." },
        { "ab​c", "INVISIBLE_CHARACTER: new text has an invisible character (U+200B) at character 3. Remove it and call again." },
        { "ab&#x200B;c", "CHARACTER_REFERENCE_NOT_ALLOWED: new text has a character reference other than &amp; &lt; &gt; &quot; &#39; &nbsp; at character 3. Remove it and call again." },
        { "ab&#8203c", "CHARACTER_REFERENCE_NOT_ALLOWED: new text has a character reference other than &amp; &lt; &gt; &quot; &#39; &nbsp; at character 3. Remove it and call again." },
        { "ab&ZeroWidthSpace;c", "CHARACTER_REFERENCE_NOT_ALLOWED: new text has a character reference other than &amp; &lt; &gt; &quot; &#39; &nbsp; at character 3. Remove it and call again." },
        { "ab&NoBreak;c", "CHARACTER_REFERENCE_NOT_ALLOWED: new text has a character reference other than &amp; &lt; &gt; &quot; &#39; &nbsp; at character 3. Remove it and call again." },
        { "a‮b", "INVISIBLE_CHARACTER: new text has an invisible character (U+202E) at character 2. Remove it and call again." },
        { "a\U000E0041b", "INVISIBLE_CHARACTER: new text has an invisible character (U+E0041) at character 2. Remove it and call again." },
        { "a️b", "INVISIBLE_CHARACTER: new text has an invisible character (U+FE0F) at character 2. Remove it and call again." },
        { "<p>x <b", "TAG_NOT_ALLOWED: new text has an unreadable tag at character 6. Remove it and call again." },
        { "<!-- hidden -->x", "TAG_NOT_ALLOWED: new text has an HTML comment at character 1. Remove it and call again." },
        { "See [the filing](/x).", "LINK_NOT_ALLOWED: new text has a Markdown link at character 5. Remove it and call again." },
        { "x ![chart](/a.png)", "LINK_NOT_ALLOWED: new text has a Markdown image at character 3. Remove it and call again." },
        { "See www.example.com for more.", "LINK_NOT_ALLOWED: new text has a web address at character 5. Remove it and call again." },
        { "<p><span dir=\"rtl;color:red\">x</span></p>", "ATTRIBUTE_NOT_ALLOWED: new text has a dir attribute other than rtl, ltr or auto on <span> at character 4. Remove it and call again." },
        { "<table><tr><td dir=\"up\">x</td></tr></table>", "ATTRIBUTE_NOT_ALLOWED: new text has a dir attribute other than rtl, ltr or auto on <td> at character 12. Remove it and call again." },
        { "<p><span lang=\"ar x\">x</span></p>", "ATTRIBUTE_NOT_ALLOWED: new text has a lang attribute that is not a language tag such as ar or en-GB on <span> at character 4. Remove it and call again." },
        { "<p><span dir=\"rtl\" onclick=\"x()\">x</span></p>", "ATTRIBUTE_NOT_ALLOWED: new text has an event attribute on <span> at character 4. Remove it and call again." },
        { "<p><span dir=\"rtl\" style=\"color:red\">x</span></p>", "ATTRIBUTE_NOT_ALLOWED: new text has a style attribute on <span> at character 4. Remove it and call again." },
    };

    [Theory]
    [MemberData(nameof(ProposalRefusals))]
    public void Problems_RefusesRatherThanCleans(string text, string message)
    {
        Assert.Equal(message, Assert.Single(ReportHtml.Problems(text)).Message);
    }

    /// <summary>Text one of the two renderers makes a link of, which the check for a plain <c>[label](address)</c> does not see.</summary>
    public static TheoryData<string, string> LinksARendererMakes => new()
    {
        { "See [the accounts][1] for more.\n\n[1]: //host.example/a", "a Markdown link definition at character 34" },
        { "See [the accounts][] for more.\n\n[the accounts]: /a", "a Markdown link definition at character 33" },
        { "Net debt rose [1].\n\n[1]: Unaudited", "a Markdown link definition at character 21" },
        { "Net debt rose[^1].\n\n[^1]: Unaudited", "a Markdown link definition at character 21" },
        { "See ![the chart][1].\n\n[1]: /a.png", "a Markdown link definition at character 23" },
        { "See [a].\n\n> [a]:\n> /b", "a Markdown link definition at character 13" },
        { "See [a].\n\n1. [a]: /b 'A title'", "a Markdown link definition at character 14" },
        { "See [a].\n\n[a]: /b (A title\\)", "a Markdown link definition at character 11" },
        { "See [a].\n\n[a]: /b \"A title\\\"", "a Markdown link definition at character 11" },
        { "<p>[a]: /b\n\nSee [a].</p>", "a Markdown link definition at character 4" },
        { "<p>See [a].</p>\n\n[a]: /b", "a Markdown link definition at character 18" },
        { "See [the [2025] accounts](//host.example/a).", "a Markdown link at character 5" },
        { "See [the audited\naccounts](//host.example/a).", "a Markdown link at character 5" },
        { "See [the \\] accounts](/a).", "a Markdown link at character 5" },
        { "See ![the\nchart](/a.png).", "a Markdown image at character 5" },
        { "| A | B |\n|---|---|\n| ` | [the\\|accounts](/a) ` |", "a Markdown link at character 27" },
        { "Ask ir@host.example for the accounts.", "text the report shows as an email or other link address at character 5" },
        { "Ask <strong>ir@host.example</strong>.", "text the report shows as an email or other link address at character 13" },
        { "Ask mailto:ir@host.example today.", "text the report shows as an email or other link address at character 5" },
        { "The accounts are at //host.example/a today.", "text the report shows as an email or other link address at character 21" },
        { "Call tel:+442079460000 today.", "text the report shows as an email or other link address at character 6" },
        { "The site is_www.host.example today.", "a web address at character 13" },
        { "The site ishttps://host.example today.", "a web address at character 12" },
    };

    /// <summary>The problem is the first of those found: a link's address can be one more.</summary>
    [Theory]
    [MemberData(nameof(LinksARendererMakes))]
    public void Problems_RefusesEveryFormOfALink(string text, string what)
    {
        Assert.StartsWith($"LINK_NOT_ALLOWED: new text has {what}. ", ReportHtml.Problems(text)[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("EBITDA was (412.6) against 388.1 [1], and net debt fell [2][3].")]
    [InlineData("Net debt [note 4] (unaudited) was (1,204).")]
    [InlineData("Revenue rose [1].\n\n[1]: Audited accounts 2025, note 4.")]
    [InlineData("Revenue rose.\n\n[2]: Accounts (audited) for the year")]
    [InlineData("* [1] Audited accounts\n* [2]: Management accounts, page 7")]
    [InlineData("| Item | 2025 | 2024 |\n|:--|--:|--:|\n| Net debt [1] | (412.6) | 388.1 |\n| Cover | 3.1x | n/a |")]
    [InlineData("<table><tbody>\n<tr>\n<td>[1]: Unaudited</td>\n<td>(412.6)</td>\n</tr></tbody></table>")]
    [InlineData("<p>Revenue rose to <fact id=\"c0\">$412m</fact> [1]. Cover: 3.1x // 2.9x and/or 1/2.</p>")]
    [InlineData("4,000 shares @ $4.25, rated BBB- / Baa3. Source: data, tel: 020 7946 0000.")]
    [InlineData("Rating: [\u25CF](to be confirmed), leverage [3](see note), cover [4](unaudited figures).")]
    [InlineData("<strong>Net debt [1]</strong><em>(412.6)</em> and <strong>EBITDA</strong> <fact id=\"c0\">[2]</fact> (88.1)")]
    [InlineData("<p>Leverage <strong>rose</strong><br>to <fact id=\"c0\">3.1x</fact></p><ul><li>One<li>Two</ul>")]
    [InlineData("[Key strengths]:\n\n- Strong cash flow\n- Low leverage")]
    [InlineData("[Key strengths]:\n\n<ul><li>Strong cash flow</li></ul>")]
    [InlineData("<p>[Key strengths]:</p><ul><li>Strong cash flow</li></ul>")]
    [InlineData("<p>[Key strengths]:</p>\n<p>Stable</p>")]
    [InlineData("[Key strengths]:\n\nStable")]
    [InlineData("[Key strengths]:\r\n \r\nStable")]
    [InlineData("EBITDA [1] <fact id=\"c0\">(412.6)</fact>")]
    [InlineData("- [x] Covenant met\n- [ ] Covenant waived")]
    [InlineData("Ratio 3 &lt; 20 &amp; rising: S&P's view.\n\n    Indented note")]
    public void Problems_PassesOrdinaryReportText(string text)
    {
        Assert.Empty(ReportHtml.Problems(text));
    }

    [Theory]
    [MemberData(nameof(StoredParagraphs))]
    public void Problems_FindsNoLinkInAStoredParagraph(string content)
    {
        IReadOnlyList<ReportHtmlProblem> problems = ReportHtml.Problems(content);

        Assert.DoesNotContain(problems, static problem => problem.Kind == ReportHtml.LINK_NOT_ALLOWED || problem.What.Contains("end tag", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(">")]
    [InlineData("[")]
    [InlineData("[a]:")]
    [InlineData("a@")]
    [InlineData("[1]: x (\n")]
    [InlineData("*_")]
    public void Problems_ReadsALongRunOfMarksToItsEnd(string repeated)
    {
        string text = string.Concat(Enumerable.Repeat(repeated, 50_000 / repeated.Length)) + " [x](/a)";

        Assert.NotEmpty(ReportHtml.Problems(text));
    }

    /// <summary>Text whose link only appears once a write, the web app or an export takes something out of it.</summary>
    public static TheoryData<string> LinksThatALaterStepJoins => new(
        "See ir</strong>@host.example.",
        "See ir</p>@host.example.",
        "See http</em>s://host.example/a.",
        "See ww</span>w.host.example.",
        "See [the accounts]</strong>(/a).",
        "See [a].\n\n[a]</em>: /b",
        "See ir</ x>@host.example.",
        "See ir</strong x>@host.example.",
        "See ir<fact id=\"c0\">@host.example</fact>.",
        "See http<fact id=\"c0\">s://host.example/a</fact>.",
        "See [the accounts]<fact id=\"c0\">(/a)</fact>.",
        "See [a].\n\n[a]<fact id=\"c0\">: /b</fact>",
        "Rated <<fact id=\"c0\">a href=/a>AA</fact>.",
        "See ir<<fact id=\"c0\">/x>@host.example</fact>.",
        "<p>See\n\nthe [a].\n\n[a]: <p>/b</p>",
        "See [a].\n\n[a]:\n><strong>/b</strong>",
        "See ir<strong>@host.example</strong>.",
        "See http<strong></strong>s://host.example/a.",
        "See [the accounts]<span>(/a)</span>.",
        "See https\\://host.example/a.",
        "See www\\.host.example.",
        "See ir\\@host.example.",
        "See \\[the accounts\\]\\(/a\\).",
        "See ir\uE000@host.example.",
        "See [the accounts]( (a title)).",
        "> [a]:\n> >\n\nSee [a].",
        "> [a]:\n> > \n\nSee [a].",
        "<p><li>See ir</p>@host.example.",
        "See **ir**@host.example.");

    [Theory]
    [MemberData(nameof(LinksThatALaterStepJoins))]
    public void Problems_RefusesALinkThatALaterStepJoins(string text)
    {
        Assert.NotEmpty(ReportHtml.Problems(text));
    }

    [Theory]
    [InlineData("Revenue </strong>rose.", "TAG_NOT_ALLOWED: new text has an end tag with no open tag to close, or out of order at character 9. Remove it and call again.")]
    [InlineData("<p>[Outlook]: Stable</p>", "LINK_NOT_ALLOWED: new text has a Markdown link definition at character 4. The report would hide this line. Drop the brackets or the colon, such as \"Outlook: Stable\", then call again.")]
    [InlineData("Converted at EUR/USD@1.08.", "LINK_NOT_ALLOWED: new text has text the report shows as an email or other link address at character 18. Remove an email address. In a price or rate, write \"at\" or put spaces around the @, then call again.")]
    [InlineData("See ir<strong>@host.example</strong>.", "LINK_NOT_ALLOWED: new text has a link or an address once the report is shown or exported, because a tag, a fact marker or a backslash stands inside it. Take the link or address out, or, if it is only brackets such as [1] before (412.6), put a space between them, then call again.")]
    [InlineData("EBITDA [1]<fact id=\"c0\">(412.6)</fact>", "LINK_NOT_ALLOWED: new text has a link or an address once the report is shown or exported, because a tag, a fact marker or a backslash stands inside it. Take the link or address out, or, if it is only brackets such as [1] before (412.6), put a space between them, then call again.")]
    [InlineData("<p><strong>Revenue</p></strong>", "TAG_NOT_ALLOWED: new text has an end tag with no open tag to close, or out of order at character 23. Remove it and call again.")]
    public void Problems_SaysHowToWriteTheTextInstead(string text, string message)
    {
        Assert.Equal(message, Assert.Single(ReportHtml.Problems(text)).Message);
    }

    [Fact]
    public void Problems_PassesAnUnmatchedEndTagTheParagraphAlreadyHolds_ButNotOneMore()
    {
        const string CURRENT = "<p>Revenue rose.</p></p>";

        Assert.Empty(ReportHtml.Problems("<p>Revenue rose 8%.</p></p>", CURRENT));
        Assert.NotEmpty(ReportHtml.Problems("<p>Revenue </em>rose 8%.</p></p>", CURRENT));
    }

    [Theory]
    [InlineData("See ir</strong>@host.example.</p>")]
    [InlineData("See http</strong>s://host.example/a.</p>")]
    [InlineData("<p>Revenue rose.</p>See ir</p>@host.example.")]
    [InlineData("<p><li>See ir</p>@host.example.</p>")]
    [InlineData("See [a].\n\n> [a]:\n> ></strong>/b")]
    [InlineData("<p>[1]: </sp\n\nan></Unaudited\n\nx [1]</p>")]
    [InlineData("> [a]:</str\rong>\n> /</em>b\n\n[a]")]
    [InlineData("<p>Revenue rose.</p>See http</p>s://host.example/a.")]
    public void Problems_RefusesALinkJoinedAcrossAnEndTagTheParagraphMayKeep(string text)
    {
        Assert.NotEmpty(ReportHtml.Problems(text, "<p>Revenue rose.</p></p></p>"));
    }

    /// <summary>The time is for a slow machine: read once, the text takes a fraction of a second, and read again from each mark it takes 6 to 25 on a fast one.</summary>
    [Theory]
    [InlineData("[a]:", "\\\"")]
    [InlineData("[a]: x", "\\\"")]
    [InlineData("[a]: x ", "\\\"")]
    [InlineData("[a]: <", "> \"")]
    [InlineData("[a]: <", ">")]
    [InlineData("", "[a]: x '\n")]
    [InlineData("a@b", ".-")]
    [InlineData("[a](", " (")]
    [InlineData("[a]", "](")]
    [InlineData("", "](a")]
    [InlineData("", "](\n>")]
    [InlineData("", "![")]
    [InlineData("", "[a]:\n>")]
    [InlineData("", "[a]: ")]
    [InlineData("", "\\")]
    [InlineData("", "`")]
    [InlineData("", "*a_")]
    [InlineData("", "a|")]
    [InlineData("", "1. ")]
    [InlineData("", "&amp;")]
    [InlineData("", "&lt;a ")]
    [InlineData("", "&lt;/")]
    [InlineData("", "a@")]
    [InlineData("", "a.")]
    [InlineData("", "tel:")]
    [InlineData("", "/")]
    [InlineData("", "<fact id=\"c0\">a</fact>")]
    [InlineData("", "<fact ")]
    [InlineData("", "<strong>a</strong>")]
    public void Problems_ReadsTextOnce_HoweverItsMarksRepeat(string start, string repeated)
    {
        string text = start + string.Concat(Enumerable.Repeat(repeated, 50_000 / repeated.Length)) + " and more";
        _ = ReportHtml.Problems("Revenue rose.");
        var watch = Stopwatch.StartNew();

        _ = ReportHtml.Problems(text, text);

        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    /// <summary>A Markdown table of 513 lines of nine bars, 4,617 bars, half as large again as the largest a run has stored.</summary>
    private static string LargeMarkdownTable(string cell)
    {
        string row = string.Concat(Enumerable.Repeat("| " + cell + " ", 8)) + "|\n";
        return row + string.Concat(Enumerable.Repeat("|---", 8)) + "|\n" + string.Concat(Enumerable.Repeat(row, 511));
    }

    public static TheoryData<string> LargeTables => new(
        LargeMarkdownTable("412"),
        LargeMarkdownTable("(412.6)"),
        "<table><tbody>" + string.Concat(Enumerable.Repeat("<tr><td>(412.6)</td><td>(3.1)%</td></tr>", 1_600)) + "</tbody></table>",
        "<p>" + string.Concat(Enumerable.Repeat("<fact id=\"c_1_[2]_(3)_4_5\">412</fact> ", 1_000)) + "</p>");

    [Theory]
    [MemberData(nameof(LargeTables))]
    public void Problems_PassesALargeTable_AndMarksInsideFactTags(string text)
    {
        Assert.Empty(ReportHtml.Problems(text));
    }

    [Theory]
    [InlineData("<p title=\"a_b_c_d_e\">412</p>", ReportHtml.ATTRIBUTE_NOT_ALLOWED)]
    [InlineData("\\<fact id=\"a_b_c_d_e\">412</fact>", ReportHtml.TEXT_TOO_LONG)]
    [InlineData("<fact id=\"a\n\n_b_c_d_e\">412</fact>", ReportHtml.TEXT_TOO_LONG)]
    public void Problems_CountsTheMarksOfATag_OnlyWhenTheParserMayReadThemAsText(string repeated, string kind)
    {
        Assert.Equal(kind, ReportHtml.Problems(string.Concat(Enumerable.Repeat(repeated, 1_000)))[0].Kind);
    }

    /// <summary>A paragraph that already holds more marks than a proposal may add.</summary>
    [Theory]
    [InlineData("<em>x</em> *a* ", 2_000, "**b**", "tildes and opening square brackets")]
    [InlineData("a_b~c ", 2_000, "_b", "tildes and opening square brackets")]
    [InlineData("[1] ", 4_000, "[2]", "tildes and opening square brackets")]
    [InlineData("a | b ", 12_000, "|", "table bars")]
    public void Problems_KeepsAParagraphOverALimitEditable_WhileTheEditAddsNoMore(string repeated, int times, string added, string named)
    {
        string current = string.Concat(Enumerable.Repeat(repeated, times)) + "\n\nRevenue rose, ask ir@host.example.";
        string edited = current.Replace("Revenue rose", "Revenue rose 8%", StringComparison.Ordinal);
        string shorter = edited[(repeated.Length * 10)..];

        Assert.Empty(ReportHtml.Problems(edited, current));
        Assert.Empty(ReportHtml.Problems(shorter, current));
        ReportHtmlProblem problem = Assert.Single(ReportHtml.Problems(edited + added, current));
        Assert.Equal(ReportHtml.TEXT_TOO_LONG, problem.Kind);
        Assert.Contains(named, problem.What, StringComparison.Ordinal);
        Assert.Equal(ReportHtml.TEXT_TOO_LONG, Assert.Single(ReportHtml.Problems(edited)).Kind);
    }

    [Fact]
    public void Problems_RefusesANewAddressInAParagraphOverALimit()
    {
        string current = string.Concat(Enumerable.Repeat("[1] ", 4_000)) + "ask ir@host.example.";

        Assert.Equal(ReportHtml.LINK_NOT_ALLOWED, Assert.Single(ReportHtml.Problems(current.Replace("ir@", "cfo@", StringComparison.Ordinal), current)).Kind);
    }

    /// <summary>The scan alone: in a text with this many brackets, the Markdown parser's own time would hide it.</summary>
    [Theory]
    [InlineData("[a](")]
    [InlineData("[](a")]
    public void AddInlineLinks_ReadsTextOnce_HoweverItsMarksRepeat(string repeated)
    {
        string text = string.Concat(Enumerable.Repeat(repeated, 50_000)) + " and more";
        var watch = Stopwatch.StartNew();

        ReportLinks.AddInlineLinks(text, []);

        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }

    /// <summary>
    /// The slowest texts found within every limit, at 50,000 characters. Each takes under a second on
    /// a fast machine; the time allowed is for a slow one.
    /// </summary>
    [Theory]
    [InlineData("(*a", 3_000, "|", 10_000, "\\(")]
    [InlineData("*a", 3_000, "|", 10_000, "<br>")]
    [InlineData("_<br>", 3_000, "|", 10_000, "!")]
    [InlineData("*[a", 1_500, "|", 10_000, "\\(")]
    [InlineData("(*a", 3_000, "(tel:", 1_000, "|")]
    [InlineData("[a](", 2_900, "|", 10_000, "`a`")]
    public void Problems_ReadsAsManyMarksAsAreAllowed_InTime(string first, int firsts, string second, int seconds, string filling)
    {
        const int LENGTH = 50_000;
        const int ROUNDS = 1_000;
        int fillings = Math.Min(10_000, (LENGTH - (first.Length * firsts) - (second.Length * seconds)) / filling.Length);
        string marks = string.Concat(Enumerable.Range(1, ROUNDS).Select(round =>
            Share(first, firsts, round) + Share(second, seconds, round) + Share(filling, fillings, round)));
        string text = "<p>Rose to <fact id=\"c0\">412</fact> and <strong>fell</strong>. " + marks.PadRight(LENGTH) + "y z</p>";
        _ = ReportHtml.Problems("Revenue rose.");
        var watch = Stopwatch.StartNew();

        IReadOnlyList<ReportHtmlProblem> problems = ReportHtml.Problems(text, text);

        Assert.DoesNotContain(problems, static problem => problem.Kind == ReportHtml.TEXT_TOO_LONG);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(15));

        static string Share(string mark, int times, int round)
        {
            return string.Concat(Enumerable.Repeat(mark, (times * round / ROUNDS) - (times * (round - 1) / ROUNDS)));
        }
    }

    [Fact]
    public void Problems_RefusesMoreAddressStartsThanAreAllowed()
    {
        ReportHtmlProblem problem = Assert.Single(ReportHtml.Problems(string.Concat(Enumerable.Repeat("(tel: x) ", 1_001))));

        Assert.Equal("more than 1,000 starts of an address such as \"tel:\"", problem.What);
    }

    [Fact]
    public void Problems_SaysWhatToDo_WhenTheTextHoldsTooManyMarks()
    {
        Assert.Equal(
            "TEXT_TOO_LONG: new text has more than 3,000 asterisks, underscores, tildes and opening square brackets. If you cannot use fewer, leave this paragraph as it is and tell the analyst. Otherwise write it with fewer of them, then call again.",
            Assert.Single(ReportHtml.Problems(string.Concat(Enumerable.Repeat("[1] ", 3_001)))).Message);
    }

    /// <summary>A renderer trims the text, so a definition behind any space at its start hides its line.</summary>
    [Theory]
    [InlineData("\u00A0[Outlook]: Stable")]
    [InlineData("\u2003 [Outlook]: Stable")]
    [InlineData("<p>\u00A0[Outlook]: Stable</p>")]
    [InlineData("Revenue rose.\n\n\u00A0[Outlook]: Stable")]
    public void Problems_RefusesALinkDefinitionBehindAnySpace(string text)
    {
        Assert.Contains(ReportHtml.Problems(text), static problem => problem.What == ReportLinks.DEFINITION);
    }

    [Theory]
    [InlineData("Our T&Cs apply.")]
    [InlineData("P&Ls and M&As.")]
    [InlineData("Q&As, R&D and S&P.")]
    public void Problems_PassesAnAmpersandThatStartsNoReference(string text)
    {
        Assert.Empty(ReportHtml.Problems(text));
    }

    [Theory]
    [InlineData("a &notit b")]
    [InlineData("a &copy b")]
    [InlineData("a &ZeroWidthSpace; b")]
    public void Problems_RefusesAReferenceABrowserDecodes(string text)
    {
        Assert.Equal(ReportHtml.CHARACTER_REFERENCE_NOT_ALLOWED, Assert.Single(ReportHtml.Problems(text)).Kind);
    }

    [Fact]
    public void Problems_PassesTheProposalTagsFactMarkersAndJoiners()
    {
        string text = "<p>Revenue &amp; costs grew <strong>12%</strong> to <fact id=\"c0\">$5.2M</fact>.<br></p>"
            + "<ul><li><em>One</em></li></ul><ol><li>Two ‍</li></ol>"
            + "<table><thead><tr><th>A</th></tr></thead><tbody><tr><td>1</td></tr></tbody><tfoot><tr><td>2</td></tr></tfoot></table>";

        Assert.Empty(ReportHtml.Problems(text));
    }

    [Theory]
    [InlineData("<table><tbody><tr><td dir=\"rtl\"><span dir=\"rtl\">شركة المثال</span></td><td>12%</td></tr></tbody></table>")]
    [InlineData("<p dir=\"auto\">Owner: <span dir=\"RTL\" lang=\"ar\">مثال</span>, <span dir=\"ltr\" lang=\"en-GB\">Example Ltd</span></p>")]
    public void Problems_PassesDirectionAndLanguageMarks_AndCleanKeepsThem(string text)
    {
        Assert.Empty(ReportHtml.Problems(text));
        Assert.Equal(text, ReportHtml.Clean(text));
    }

    [Fact]
    public void Clean_LeavesTextThatPassesAProposalAsItWas()
    {
        string text = "<p>Revenue grew <strong>12%</strong> to <fact id=\"c0\">$5.2M</fact>.</p>";

        Assert.Equal(text, ReportHtml.Clean(text));
    }

    private static List<AllowlistCase> LoadCases()
    {
        return JsonSerializer.Deserialize<AllowlistFile>(
            File.ReadAllText(FixturePath("report-html-allowlist.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!.Cases;
    }

    private static string FixturePath(string name)
    {
        return Path.Combine(AppContext.BaseDirectory, "ReportAgent", "Fixtures", name);
    }

    public sealed record AllowlistFile(List<AllowlistCase> Cases);

    public sealed record AllowlistCase(string Name, string Html, List<string> Keep, List<string> Drop, List<string>? KeepText, List<string>? DropText);
}
