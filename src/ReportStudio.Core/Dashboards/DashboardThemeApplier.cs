using ReportStudio.Models;

namespace ReportStudio.Dashboards;

/// <summary>
/// Applies dashboard design tokens to cards by writing concrete card settings (custom colours,
/// radius, shadow, font, chart colours). Doing it here — not in each renderer — means the
/// designer, the preview and the exported HTML/PDF/PNG always agree, and the operation is easy
/// to undo or re-run when the tokens change. Only tokens that are actually set are applied.
/// </summary>
public static class DashboardThemeApplier
{
    /// <summary>
    /// Applies <paramref name="theme"/> to the cards selected by the scope and returns how many
    /// cards were touched. Scope rules: a non-empty <paramref name="cardIds"/> wins; otherwise a
    /// non-empty <paramref name="canvasId"/> limits the change to that canvas; otherwise every
    /// canvas is restyled and the canvas background token is applied to the whole report.
    /// </summary>
    public static int Apply(DashboardDefinition dashboard, DashboardTheme? theme,
        string? canvasId = null, IReadOnlyCollection<string>? cardIds = null)
    {
        var tokens = DashboardThemeRules.Normalize(theme);
        if (tokens is null) return 0;

        var canvases = dashboard.Canvases ?? new List<DashboardCanvas>();
        var cardFilter = cardIds is { Count: > 0 }
            ? cardIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;
        var scopedToCanvas = cardFilter is null && !string.IsNullOrWhiteSpace(canvasId);
        var wholeReport = cardFilter is null && !scopedToCanvas;

        if (wholeReport && tokens.Background is not null)
        {
            dashboard.BackgroundMode = "custom";
            dashboard.Background = tokens.Background;
        }

        var palette = DashboardThemeRules.ResolveChartColors(tokens);
        var paletteExplicit = tokens.Primary is not null || tokens.ChartColors.Count > 0;
        var changed = 0;

        foreach (var canvas in canvases)
        {
            if (scopedToCanvas && !string.Equals(canvas.Id, canvasId, StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var card in canvas.Cards ?? new List<DashboardCard>())
            {
                if (cardFilter is not null && !cardFilter.Contains(card.Id ?? "")) continue;

                var touched = false;

                if (tokens.Surface is not null && !card.Transparent)
                {
                    card.BackgroundMode = "custom";
                    card.Background = tokens.Surface;
                    touched = true;

                    // A new surface without an explicit text token must still be readable.
                    if (tokens.Text is null && DashboardThemeRules.TryParseHex(tokens.Surface, out _, out _, out _))
                    {
                        card.TextColorMode = "custom";
                        card.Color = DashboardThemeRules.ContrastInk(tokens.Surface);
                    }
                }

                if (tokens.Border is not null)
                {
                    card.BorderMode = "custom";
                    card.BorderColor = tokens.Border;
                    touched = true;
                }

                if (tokens.Text is not null)
                {
                    card.TextColorMode = "custom";
                    card.Color = tokens.Text;
                    touched = true;
                }

                if (tokens.Radius is not null)
                {
                    card.CornerRadius = tokens.Radius.Value;
                    touched = true;
                }

                if (tokens.Padding is not null)
                {
                    card.Padding = tokens.Padding.Value;
                    touched = true;
                }

                if (tokens.Shadow is not null)
                {
                    card.Shadow = tokens.Shadow.Value;
                    touched = true;
                }

                if (tokens.FontFamily.Length > 0)
                {
                    card.FontFamily = tokens.FontFamily;
                    touched = true;
                }

                if (paletteExplicit && string.Equals(card.Type, "chart", StringComparison.OrdinalIgnoreCase))
                {
                    if (tokens.Primary is not null) card.ChartColor = tokens.Primary;
                    card.SeriesColors = palette.ToList();
                    touched = true;
                }

                if (touched) changed++;
            }
        }

        return changed;
    }
}
