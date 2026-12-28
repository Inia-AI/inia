using System.Globalization;
using System.Xml.Linq;
using IniaAi.FileFormats.Excel.CellCheck;

namespace IniaAi.FileFormats.Excel.Preview;

/// <summary>
/// The number format and the plain look of each cell style of a workbook: bold, a solid fill, alignment and the lines
/// above and below. A fill is read as a direct colour or as one of the theme's; the old numbered palette, patterns and
/// conditional formats are left out.
/// </summary>
internal sealed class CellLooks
{
    private const string STYLES_PART = "xl/styles.xml";
    private const string THEME_PART = "xl/theme/theme1.xml";
    private const string WHITE = "#FFFFFF";
    private const string SOLID = "solid";
    private const string NO_LINE = "none";
    private const string VALUE_ATTRIBUTE = "val";
    private const string LEFT = "left";
    private const string CENTER = "center";
    private const string CENTER_ACROSS = "centerContinuous";
    private const string RIGHT = "right";
    private const int HEX_DIGITS = 6;
    private const int MAX_INDENT = 15;

    private static readonly XNamespace _drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly PreviewStyle _plain = new(false, null, null, false, 0, false, false);

    // A theme colour is numbered with its light and dark pairs the other way round from how the theme lists them.
    private static readonly int[] _themeOrder = [1, 0, 3, 2];

    private readonly List<string> _formats;
    private readonly List<PreviewStyle> _looks;
    private readonly List<PreviewStyle> _used = [];
    private readonly Dictionary<PreviewStyle, int> _places = [];

    private CellLooks(List<string> formats, List<PreviewStyle> looks)
    {
        _formats = formats;
        _looks = looks;
    }

    /// <summary>The looks <see cref="Place"/> was asked for, in the order it numbered them.</summary>
    public IReadOnlyList<PreviewStyle> Used => _used;

    public static CellLooks Read(CellCheckPackage package)
    {
        XElement? styles = package.Xml(STYLES_PART)?.Root;
        List<string?> theme = [.. (package.Xml(THEME_PART)?.Root?.Descendants(_drawing + "clrScheme").FirstOrDefault()?.Elements() ?? [])
            .Select(static colour => (string?)colour.Element(_drawing + "srgbClr")?.Attribute(VALUE_ATTRIBUTE)
                ?? (string?)colour.Element(_drawing + "sysClr")?.Attribute("lastClr"))];
        List<bool> bold = [.. Entries(styles, "fonts").Select(static font => font.Element(CellCheckWorkbook.SpreadsheetMl + "b") is { } b && ((string?)b.Attribute(VALUE_ATTRIBUTE) ?? "1") is not ("0" or "false"))];
        List<string?> fills = [.. Entries(styles, "fills").Select(fill => Fill(fill, theme))];
        List<(bool Above, bool Below)> lines = [.. Entries(styles, "borders").Select(static border => (HasLine(border, "top"), HasLine(border, "bottom")))];
        List<PreviewStyle> looks = [.. Entries(styles, "cellXfs").Select(format =>
        {
            XElement? alignment = format.Element(CellCheckWorkbook.SpreadsheetMl + "alignment");
            (bool above, bool below) = At(lines, format, "borderId");
            return new PreviewStyle(
                At(bold, format, "fontId"),
                At(fills, format, "fillId"),
                (string?)alignment?.Attribute("horizontal") switch
                {
                    LEFT => LEFT,
                    RIGHT => RIGHT,
                    CENTER or CENTER_ACROSS => CENTER,
                    _ => null,
                },
                IsOn(alignment?.Attribute("wrapText")),
                Math.Min(MAX_INDENT, Number(alignment?.Attribute("indent")) ?? 0),
                above,
                below);
        })];
        return new CellLooks(WorkbookFacts.StyleFormats(package), looks);
    }

    /// <summary>The number format of a cell with style <paramref name="style"/>, as <see cref="WorkbookFacts.Shown"/> reads one.</summary>
    public string Format(int style)
    {
        return style < _formats.Count ? _formats[style] : ExcelNumberText.GENERAL;
    }

    /// <summary>The place in <see cref="Used"/> of the look of style <paramref name="style"/>; null when it looks plain.</summary>
    public int? Place(int style)
    {
        PreviewStyle look = style < _looks.Count ? _looks[style] : _plain;
        if (look == _plain)
        {
            return null;
        }

        if (!_places.TryGetValue(look, out int place))
        {
            place = _used.Count;
            _used.Add(look);
            _places[look] = place;
        }

        return place;
    }

    public static bool IsOn(XAttribute? attribute)
    {
        return (string?)attribute is "1" or "true";
    }

    public static int? Number(XAttribute? attribute)
    {
        return int.TryParse((string?)attribute, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : null;
    }

    private static IEnumerable<XElement> Entries(XElement? styles, string list)
    {
        return styles?.Element(CellCheckWorkbook.SpreadsheetMl + list)?.Elements() ?? [];
    }

    private static T? At<T>(List<T> entries, XElement format, string attribute)
    {
        return Number(format.Attribute(attribute)) is { } index && index < entries.Count ? entries[index] : default;
    }

    private static bool HasLine(XElement border, string side)
    {
        return (string?)border.Element(CellCheckWorkbook.SpreadsheetMl + side)?.Attribute("style") is { } style && style != NO_LINE;
    }

    private static string? Fill(XElement fill, List<string?> theme)
    {
        XElement? pattern = fill.Element(CellCheckWorkbook.SpreadsheetMl + "patternFill");
        XElement? colour = pattern?.Element(CellCheckWorkbook.SpreadsheetMl + "fgColor");
        if (colour is null || (string?)pattern!.Attribute("patternType") != SOLID)
        {
            return null;
        }

        string? hex = (string?)colour.Attribute("rgb");
        if (Number(colour.Attribute("theme")) is { } index)
        {
            int listed = index < _themeOrder.Length ? _themeOrder[index] : index;
            hex = listed < theme.Count ? theme[listed] : null;
        }

        if (hex is null || hex.Length < HEX_DIGITS || !int.TryParse(hex.AsSpan(hex.Length - HEX_DIGITS), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
        {
            return null;
        }

        _ = double.TryParse((string?)colour.Attribute("tint"), NumberStyles.Float, CultureInfo.InvariantCulture, out double tint);
        string shown = Tinted(rgb, Math.Clamp(tint, -1, 1));
        return shown == WHITE ? null : shown;
    }

    /// <summary>The colour made darker by a tint below 0 and lighter by one above it, by its lightness, as Excel does.</summary>
    private static string Tinted(int rgb, double tint)
    {
        double red = ((rgb >> 16) & 0xFF) / 255d;
        double green = ((rgb >> 8) & 0xFF) / 255d;
        double blue = (rgb & 0xFF) / 255d;
        double high = Math.Max(red, Math.Max(green, blue));
        double low = Math.Min(red, Math.Min(green, blue));
        double lightness = (high + low) / 2;
        double wanted = tint < 0 ? lightness * (1 + tint) : lightness + ((1 - lightness) * tint);
        double reach = 1 - Math.Abs((2 * lightness) - 1);
        double chroma = reach == 0 ? 0 : (high - low) / reach * (1 - Math.Abs((2 * wanted) - 1));
        double middle = (high + low) / 2;
        double scale = high == low ? 0 : chroma / (high - low);
        return "#" + Channel(red) + Channel(green) + Channel(blue);

        string Channel(double value)
        {
            int channel = (int)Math.Round(Math.Clamp(wanted + ((value - middle) * scale), 0, 1) * 255);
            return channel.ToString("X2", CultureInfo.InvariantCulture);
        }
    }
}
