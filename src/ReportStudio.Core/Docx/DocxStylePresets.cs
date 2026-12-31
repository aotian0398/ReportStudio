using ReportStudio.Dashboards;
using ReportStudio.Models;

namespace ReportStudio.Docx;

/// <summary>One curated Word template look: readable colours, typography and a chart palette.</summary>
public sealed record DocxStylePreset(
    string Key,
    string Title,
    string Primary,
    string Accent,
    string Text,
    string Muted,
    string Border,
    string Surface,
    string Band,
    IReadOnlyList<string> ChartColors)
{
    // OOXML colour attributes carry bare hex digits (no leading '#').
    public string PrimaryXml => Primary.TrimStart('#');
    public string AccentXml => Accent.TrimStart('#');
    public string TextXml => Text.TrimStart('#');
    public string MutedXml => Muted.TrimStart('#');
    public string BorderXml => Border.TrimStart('#');
    public string SurfaceXml => Surface.TrimStart('#');
    public string BandXml => Band.TrimStart('#');
}

/// <summary>
/// Curated visual styles offered to the AI Word-draft tool. The model only picks a preset key;
/// the deterministic builder maps the palette onto Word styles, table shading and chart colours,
/// so a generated template never carries random hex values. Every preset keeps body text and
/// table-header text at WCAG AA (>= 4.5:1) contrast on its background.
/// </summary>
public static class DocxStylePresets
{
    public static readonly IReadOnlyList<DocxStylePreset> All = new List<DocxStylePreset>
    {
        new("default", "默认清透",
            Primary: "#0f766e", Accent: "#d97706", Text: "#111827", Muted: "#6b7280",
            Border: "#e2e8f0", Surface: "#ffffff", Band: "#f0fdfa",
            ChartColors: new[] { "#0f766e", "#3b82f6", "#d97706", "#dc2626", "#7c3aed", "#059669", "#db2777", "#64748b" }),
        new("business", "商务蓝",
            Primary: "#2563eb", Accent: "#d97706", Text: "#0f172a", Muted: "#64748b",
            Border: "#e2e8f0", Surface: "#ffffff", Band: "#f1f5f9",
            ChartColors: new[] { "#2563eb", "#0ea5e9", "#d97706", "#059669", "#7c3aed", "#dc2626", "#64748b", "#db2777" }),
        new("tech", "科技青",
            Primary: "#0e7490", Accent: "#4f46e5", Text: "#0f172a", Muted: "#64748b",
            Border: "#cbd5e1", Surface: "#ffffff", Band: "#ecfeff",
            ChartColors: new[] { "#0e7490", "#4f46e5", "#06b6d4", "#f59e0b", "#10b981", "#f43f5e", "#8b5cf6", "#64748b" }),
        new("warm", "暖阳橙",
            Primary: "#c2410c", Accent: "#0f766e", Text: "#1c1917", Muted: "#78716c",
            Border: "#e7e5e4", Surface: "#ffffff", Band: "#fff7ed",
            ChartColors: new[] { "#ea580c", "#f59e0b", "#0d9488", "#3b82f6", "#8b5cf6", "#16a34a", "#db2777", "#78716c" })
    };

    public static DocxStylePreset Default => All[0];

    /// <summary>Finds a preset by key or display title; returns null when unknown.</summary>
    public static DocxStylePreset? Find(string? key)
    {
        var text = (key ?? "").Trim();
        if (text.Length == 0) return null;
        return All.FirstOrDefault(preset =>
            string.Equals(preset.Key, text, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(preset.Title, text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when the primary fill / headline colour and header text stay AA-readable.</summary>
    public static bool IsReadableOn(string background, string foreground) =>
        DashboardThemeRules.ContrastRatio(background, foreground) >= 4.5;
}
