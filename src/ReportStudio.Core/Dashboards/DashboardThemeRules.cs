using ReportStudio.Models;

namespace ReportStudio.Dashboards;

/// <summary>
/// Deterministic rules for dashboard design tokens: validation/normalisation, chart palette
/// resolution and contrast-safe ink selection. The API validation, the theme applier and (later)
/// the AI tools all share these rules so the same tokens always mean the same pixels.
/// </summary>
public static class DashboardThemeRules
{
    /// <summary>Default series palette; matches the designer and the standalone HTML renderer.</summary>
    public static readonly string[] DefaultChartColors =
    {
        "#0d9488", "#3b82f6", "#f59e0b", "#ef4444", "#8b5cf6", "#10b981", "#ec4899", "#64748b"
    };

    public const int MaxChartColors = 8;
    public const double MinRadius = 0;
    public const double MaxRadius = 48;
    public const double MinPadding = 0;
    public const double MaxPadding = 64;
    /// <summary>WCAG AA contrast for normal text; below this the text token is replaced by the contrast ink.</summary>
    public const double MinTextContrast = 4.5;

    private const string DarkInk = "#111827";
    private const string LightInk = "#ffffff";

    /// <summary>
    /// Cleans a theme: keeps only hex colours, clamps the radius, validates font/shadow and drops
    /// empty chart colours. Returns null when nothing is set, so untouched dashboards store no theme.
    /// </summary>
    public static DashboardTheme? Normalize(DashboardTheme? theme)
    {
        if (theme is null) return null;

        var result = new DashboardTheme
        {
            Primary = Hex(theme.Primary),
            Accent = Hex(theme.Accent),
            Positive = Hex(theme.Positive),
            Negative = Hex(theme.Negative),
            Background = Hex(theme.Background),
            Surface = Hex(theme.Surface),
            Text = Hex(theme.Text),
            Muted = Hex(theme.Muted),
            Border = Hex(theme.Border),
            Radius = theme.Radius is { } radius && double.IsFinite(radius)
                ? Math.Clamp(Math.Round(radius), MinRadius, MaxRadius)
                : null,
            Padding = theme.Padding is { } padding && double.IsFinite(padding)
                ? Math.Clamp(Math.Round(padding), MinPadding, MaxPadding)
                : null,
            Shadow = theme.Shadow,
            FontFamily = NormalizeFontFamily(theme.FontFamily),
            ChartColors = new List<string>()
        };

        foreach (var color in theme.ChartColors ?? new List<string>())
        {
            var hex = Hex(color);
            if (hex is null) continue;
            result.ChartColors.Add(hex);
            if (result.ChartColors.Count >= MaxChartColors) break;
        }

        var isEmpty = result.Primary is null && result.Accent is null && result.Positive is null &&
                      result.Negative is null && result.Background is null && result.Surface is null &&
                      result.Text is null && result.Muted is null && result.Border is null &&
                      result.Radius is null && result.Padding is null && result.Shadow is null &&
                      result.FontFamily.Length == 0 && result.ChartColors.Count == 0;
        return isEmpty ? null : result;
    }

    /// <summary>
    /// Series palette for a theme: the default palette, index 0 replaced by <see cref="DashboardTheme.Primary"/>
    /// when set, then overlaid entry by entry with <see cref="DashboardTheme.ChartColors"/>.
    /// </summary>
    public static IReadOnlyList<string> ResolveChartColors(DashboardTheme? theme)
    {
        var palette = DefaultChartColors.ToArray();
        var primary = Hex(theme?.Primary);
        if (primary is not null) palette[0] = primary;
        var custom = theme?.ChartColors ?? new List<string>();
        for (var i = 0; i < custom.Count && i < palette.Length; i++)
        {
            var hex = Hex(custom[i]);
            if (hex is not null) palette[i] = hex;
        }
        return palette;
    }

    /// <summary>Lower-case #rgb / #rrggbb, or null when the value is not a plain hex colour.</summary>
    public static string? Hex(string? value)
    {
        var text = (value ?? "").Trim().ToLowerInvariant();
        if (text.Length == 4 && text[0] == '#')
        {
            // Expand #abc to #aabbcc so downstream parsers only handle six digits.
            if (IsHex(text[1]) && IsHex(text[2]) && IsHex(text[3]))
                return $"#{text[1]}{text[1]}{text[2]}{text[2]}{text[3]}{text[3]}";
            return null;
        }
        if (text.Length == 7 && text[0] == '#' &&
            IsHex(text[1]) && IsHex(text[2]) && IsHex(text[3]) &&
            IsHex(text[4]) && IsHex(text[5]) && IsHex(text[6]))
            return text;
        return null;
    }

    public static bool TryParseHex(string? value, out int r, out int g, out int b)
    {
        r = g = b = 0;
        var hex = Hex(value);
        if (hex is null) return false;
        r = Convert.ToInt32(hex.Substring(1, 2), 16);
        g = Convert.ToInt32(hex.Substring(3, 2), 16);
        b = Convert.ToInt32(hex.Substring(5, 2), 16);
        return true;
    }

    /// <summary>WCAG relative luminance of a hex colour (black = 0, white = 1).</summary>
    public static double RelativeLuminance(string? value)
    {
        if (!TryParseHex(value, out var r, out var g, out var b)) return 1;
        static double Channel(int c)
        {
            var s = c / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
    }

    /// <summary>Picks dark or white text, whichever has the higher WCAG contrast against the surface.</summary>
    public static string ContrastInk(string? surface)
    {
        if (!TryParseHex(surface, out _, out _, out _)) return DarkInk;
        var background = RelativeLuminance(surface);
        var dark = ContrastRatio(background, RelativeLuminance(DarkInk));
        var light = ContrastRatio(background, RelativeLuminance(LightInk));
        return light > dark ? LightInk : DarkInk;
    }

    /// <summary>WCAG contrast ratio between two hex colours (1 = identical, 21 = black on white).</summary>
    public static double ContrastRatio(string? first, string? second)
    {
        if (!TryParseHex(first, out _, out _, out _) || !TryParseHex(second, out _, out _, out _)) return 0;
        return ContrastRatio(RelativeLuminance(first), RelativeLuminance(second));
    }

    private static double ContrastRatio(double a, double b)
    {
        var lighter = Math.Max(a, b);
        var darker = Math.Min(a, b);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static string NormalizeFontFamily(string? value)
    {
        var family = (value ?? "").Trim().ToLowerInvariant();
        return family is "sans" or "serif" or "kai" or "mono" ? family : "";
    }

    private static bool IsHex(char ch) =>
        ch is >= '0' and <= '9' or >= 'a' and <= 'f';
}
