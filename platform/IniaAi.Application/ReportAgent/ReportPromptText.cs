using System.Text.RegularExpressions;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// Text the platform did not write, made safe to stand beside its own words in what Inia reads: a
/// heading, a document's name, the passage the analyst selected. The report's text and the
/// documents come from other people, so none of it may look like a new line of the platform's or
/// like the block that says what changed since Inia's last answer.
/// </summary>
internal static partial class ReportPromptText
{
    /// <summary><paramref name="text"/> on one line: each run of line breaks and control characters is a space, and no tag is the platform's.</summary>
    public static string OneLine(string? text)
    {
        return WithoutPlatformTags(LineBreakRegex().Replace(text ?? string.Empty, " ")).Trim();
    }

    /// <summary>
    /// <paramref name="text"/> with the <c>&lt;</c> of anything that reads as a
    /// <c>since_last_answer</c> tag written <c>&amp;lt;</c>, whatever its case, and with any spaces, marks or
    /// hidden characters between its letters. Every other character stays.
    /// </summary>
    public static string WithoutPlatformTags(string text)
    {
        return PlatformTagRegex().Replace(text, "&lt;");
    }

    [GeneratedRegex(@"[\p{Cc}\p{Zl}\p{Zp}]+")]
    private static partial Regex LineBreakRegex();

    [GeneratedRegex(
        @"<(?=(?>(?:[^\w<]|_)*)s(?>(?:[^\w<]|_)*)i(?>(?:[^\w<]|_)*)n(?>(?:[^\w<]|_)*)c(?>(?:[^\w<]|_)*)e(?>(?:[^\w<]|_)*)l(?>(?:[^\w<]|_)*)a(?>(?:[^\w<]|_)*)s(?>(?:[^\w<]|_)*)t(?>(?:[^\w<]|_)*)a(?>(?:[^\w<]|_)*)n(?>(?:[^\w<]|_)*)s(?>(?:[^\w<]|_)*)w(?>(?:[^\w<]|_)*)e(?>(?:[^\w<]|_)*)r)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlatformTagRegex();
}
