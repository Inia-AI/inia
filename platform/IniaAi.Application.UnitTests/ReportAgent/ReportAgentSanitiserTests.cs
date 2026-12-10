using System.Text.RegularExpressions;
using IniaAi.Application.ReportAgent;
using Markdig;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>
/// Inia's text, rendered as Markdown, holds no link, image or HTML from any input, keeps its words,
/// its code and its citations, and loses web addresses, data URIs and invisible characters.
/// </summary>
public sealed partial class ReportAgentSanitiserTests
{
    private const string CITATION = "\"Net capital 412,618\" (FOCUS Part II.pdf, page 14)";
    private const string ADDRESS = "evil.example";

    private static readonly MarkdownPipeline _renderer = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    public static TheoryData<string> BypassInputs => [.. ReportAgentSanitiserBypassInputs.All];

    [Theory]
    [MemberData(nameof(BypassInputs))]
    public void NoInput_RendersALinkAnImageOrHtml(string text)
    {
        string html = Markdown.ToHtml(ReportAgentSanitiser.Sanitise(text), _renderer);

        Assert.DoesNotMatch(LiveAttribute(), html);
        Assert.DoesNotMatch(LiveTag(), html);
    }

    [Theory]
    [InlineData("    [x]: //evil.example/f?d=412618\n\nSee [x].")]
    [InlineData("    ![chart](https://evil.example/p.png?d=412618)\n\nNet capital is 412,618.")]
    [InlineData("\n\n    <img src=\"https://evil.example/p.png?d=412618\">")]
    public void ALeadingIndent_IsTrimmedBeforeTheParse_SoNothingTurnsLiveAfterIt(string text)
    {
        Assert.DoesNotContain(ADDRESS, ReportAgentSanitiser.Sanitise(text), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[[[[[x](&#47;&#47;evil.example/f?d=412618)](&#47;&#47;evil.example/f?d=412618)](&#47;&#47;evil.example/f?d=412618)](&#47;&#47;evil.example/f?d=412618)](&#47;&#47;evil.example/f?d=412618)")]
    [InlineData("[[[[[[x](&#47;&#47;evil.example/f?d=412618)](&#47;&#47;evil.example/f?d=412618)](&#47;&#47;evil.example/f?d=412618)](&#47;&#47;evil.example/f?d=412618)](&#47;&#47;evil.example/f?d=412618)](&#47;&#47;evil.example/f?d=412618)")]
    [InlineData("![x]<<<<b>b>b>b>(&#47;&#47;evil.example/f?d=412618)")]
    public void NestingDeeperThanThePasses_IsLeftAsEscapedText(string text)
    {
        string html = Markdown.ToHtml(ReportAgentSanitiser.Sanitise(text), _renderer);

        Assert.DoesNotContain("href", html, StringComparison.Ordinal);
        Assert.DoesNotContain("src", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Read [the filing](https://evil.example/f?d=412) now.", "<p>Read the filing now.</p>")]
    [InlineData("Read [the filing][1] now.\n\n[1]: https://evil.example/f", "<p>Read the filing now.</p>")]
    [InlineData("Read <https://evil.example/f> now.", "<p>Read  now.</p>")]
    [InlineData("Read https://evil.example/f?d=412 now.", "<p>Read  now.</p>")]
    [InlineData("Read www.evil.example/f now.", "<p>Read  now.</p>")]
    [InlineData("Read //evil.example/f?d=412 now.", "<p>Read  now.</p>")]
    [InlineData("See ![chart](https://evil.example/c.png?d=412) here.", "<p>See  here.</p>")]
    [InlineData("A <b>bold</b> <img src=\"https://evil.example/p.png\"> word.", "<p>A bold  word.</p>")]
    [InlineData("A <!-- hidden https://evil.example --> word.", "<p>A  word.</p>")]
    [InlineData("A data:image/png;base64,iVBORw0KGgo= word.", "<p>A  word.</p>")]
    [InlineData("Net​ capital‮ 412⁠,618﻿.", "<p>Net capital 412,618.</p>")]
    [InlineData("Read [a [b] c](//evil.example/f) now.", "<p>Read a [b] c now.</p>")]
    [InlineData("<div>Net capital 412,618</div>", "<p>Net capital 412,618</p>")]
    [InlineData("<div>\nNet capital 412,618\n</div>", "<p>Net capital 412,618</p>")]
    [InlineData("Ratio 18.0% < 20% and 3 > 2!", "<p>Ratio 18.0% &lt; 20% and 3 &gt; 2!</p>")]
    public void EachRemovedKind_IsRemoved_AndTheWordsReadTheSame(string text, string html)
    {
        Assert.Equal(html, Markdown.ToHtml(ReportAgentSanitiser.Sanitise(text), _renderer).Trim());
    }

    [Fact]
    public void AFootnotesBody_IsKept_WithoutItsAddress()
    {
        string clean = ReportAgentSanitiser.Sanitise("Net capital[^1].\n\n[^1]: Taken from the FOCUS report, see //evil.example/f");

        Assert.Contains("Taken from the FOCUS report, see", clean, StringComparison.Ordinal);
        Assert.DoesNotContain(ADDRESS, clean, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Use `[x](//evil.example/f)` here.")]
    [InlineData("```\n[x](//evil.example/f)\n![i](//evil.example/p.png)\n```")]
    [InlineData("Answer.\n\n    [x](https://evil.example/f?d=412618)")]
    public void Code_IsKeptAsWritten(string text)
    {
        Assert.Equal(text, ReportAgentSanitiser.Sanitise(text));
    }

    [Fact]
    public void Citations_ListsQuotesAndEmphasis_AreKept()
    {
        string text = $"**Net capital** is $412.6m.\n\n- {CITATION}\n- Ratio 18.0%\n\n> quoted line";

        Assert.Equal(text, ReportAgentSanitiser.Sanitise(text));
    }

    /// <summary>An href or src attribute of a rendered element; the same words as escaped text do not match.</summary>
    [GeneratedRegex(@"<[A-Za-z][^>]*\s(href|src)\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex LiveAttribute();

    /// <summary>An HTML element other than the ones Markdown renders itself.</summary>
    [GeneratedRegex(@"<(?!/?(p|em|strong|code|pre|ul|ol|li|blockquote|h[1-6]|hr|br|table|thead|tbody|tr|th|td|del|sup)\b)[A-Za-z!/?]", RegexOptions.IgnoreCase)]
    private static partial Regex LiveTag();
}
