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
