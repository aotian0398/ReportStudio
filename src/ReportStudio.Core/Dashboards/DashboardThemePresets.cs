using ReportStudio.Models;

namespace ReportStudio.Dashboards;

/// <summary>One curated report style: a complete, readable combination of design tokens.</summary>
public sealed record DashboardThemePreset(string Key, string Title, DashboardTheme Tokens);

/// <summary>
/// Curated report styles offered to the AI styling tool and mirrored by the designer's preset
/// chips. The model picks a preset and may override a few tokens, so it never has to invent a
/// whole colour scheme of random hex values (readability and contrast stay under our control).
/// </summary>
public static class DashboardThemePresets
{
    public static readonly IReadOnlyList<DashboardThemePreset> All = new List<DashboardThemePreset>
    {
        new("default", "默认清透", new DashboardTheme
        {
            Primary = "#0d9488", Accent = "#f59e0b", Positive = "#16a34a", Negative = "#dc2626",
            Background = "#eef2f6", Surface = "#ffffff", Text = "#111827", Muted = "#6b7280", Border = "#e5e7eb",
            Radius = 10, Padding = 16, Shadow = true, FontFamily = "",
            ChartColors = { "#0d9488", "#3b82f6", "#f59e0b", "#ef4444", "#8b5cf6", "#10b981", "#ec4899", "#64748b" }
        }),
        new("business", "商务蓝", new DashboardTheme
        {
            Primary = "#2563eb", Accent = "#f59e0b", Positive = "#16a34a", Negative = "#dc2626",
            Background = "#f1f5f9", Surface = "#ffffff", Text = "#0f172a", Muted = "#64748b", Border = "#e2e8f0",
            Radius = 10, Padding = 16, Shadow = true, FontFamily = "sans",
            ChartColors = { "#2563eb", "#38bdf8", "#f59e0b", "#10b981", "#8b5cf6", "#ef4444", "#64748b", "#ec4899" }
        }),
        new("cockpit", "深色驾驶舱", new DashboardTheme
        {
            Primary = "#38bdf8", Accent = "#fbbf24", Positive = "#34d399", Negative = "#f87171",
            Background = "#0f172a", Surface = "#1e293b", Text = "#e2e8f0", Muted = "#94a3b8", Border = "#334155",
            Radius = 12, Padding = 14, Shadow = true, FontFamily = "sans",
            ChartColors = { "#38bdf8", "#818cf8", "#34d399", "#fbbf24", "#f472b6", "#f87171", "#a78bfa", "#94a3b8" }
        }),
        new("warm", "暖阳橙", new DashboardTheme
        {
            Primary = "#ea580c", Accent = "#0d9488", Positive = "#16a34a", Negative = "#dc2626",
            Background = "#fff7ed", Surface = "#ffffff", Text = "#1c1917", Muted = "#78716c", Border = "#fed7aa",
            Radius = 14, Padding = 18, Shadow = true, FontFamily = "",
            ChartColors = { "#ea580c", "#f59e0b", "#0d9488", "#3b82f6", "#8b5cf6", "#16a34a", "#ec4899", "#78716c" }
        })
    };

    /// <summary>Finds a preset by key (default / business / cockpit / warm) or by its display title.</summary>
    public static DashboardThemePreset? Find(string? key)
    {
        var text = (key ?? "").Trim();
        if (text.Length == 0) return null;
        return All.FirstOrDefault(preset =>
            string.Equals(preset.Key, text, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(preset.Title, text, StringComparison.OrdinalIgnoreCase));
    }
}
