using System.Globalization;
using System.Text.RegularExpressions;

namespace IniaAi.Common.Text;

/// <summary>
/// Whether a style names a resource the browser would fetch on its own, such as a background image:
/// <c>url()</c>, <c>image()</c>, <c>image-set()</c>, <c>cross-fade()</c> or <c>element()</c>, read
/// after CSS escapes are undone so that <c>u\72l(</c> counts too.
/// </summary>
public static partial class CssResources
{
    private const string REPLACEMENT_CHARACTER = "\uFFFD";
    private const int HIGHEST_CODE_POINT = 0x10FFFF;

    public static bool NamesAResource(string style)
    {
        return ResourceFunctionRegex().IsMatch(UnescapeCss(style));
    }

    private static string UnescapeCss(string value)
    {
        return CssEscapeRegex().Replace(value, static match =>
        {
            if (!match.Groups[1].Success)
            {
                return match.Groups[2].Value;
            }

            int codePoint = int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return codePoint is 0 or > HIGHEST_CODE_POINT || codePoint is >= 0xD800 and <= 0xDFFF
                ? REPLACEMENT_CHARACTER
                : char.ConvertFromUtf32(codePoint);
        });
    }

    [GeneratedRegex(@"(?:url|image|image-set|cross-fade|element)\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex ResourceFunctionRegex();

    [GeneratedRegex(@"\\(?:([0-9a-fA-F]{1,6})\s?|([\s\S]))")]
    private static partial Regex CssEscapeRegex();
}
