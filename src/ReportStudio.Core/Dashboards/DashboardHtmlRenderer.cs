using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ReportStudio.Metrics;
using ReportStudio.Data;
using ReportStudio.Models;

namespace ReportStudio.Dashboards;

/// <summary>
/// Renders a dashboard canvas to a standalone HTML document (inline CSS/SVG, base64 images).
/// The same document is used for offline viewing and, through PdfService, PDF export.
/// </summary>
public static class DashboardHtmlRenderer
{
    private static readonly string[] Palette =
    {
        "#0d9488", "#3b82f6", "#f59e0b", "#ef4444", "#8b5cf6", "#10b981", "#ec4899", "#64748b"
    };

    public static string Render(
        DashboardDefinition dashboard,
        IReadOnlyList<DashboardCanvas> canvases,
        Func<DashboardCanvas, DashboardCard, DashboardCardData?> data,
        IReadOnlyDictionary<string, string> images,
        bool navigation)
    {
        var list = canvases.Where(c => c is not null).ToList();
        if (list.Count == 0) list.Add(new DashboardCanvas { Id = "empty", Name = "空白画布" });
        var start = list.FirstOrDefault(c => c.IsStart) ?? list[0];

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append("<title>").Append(E(dashboard.Name)).Append("</title>");
        sb.Append("<style>").Append(Css).Append("</style>");
        if (!navigation)
        {
            // Match the PDF page to the canvas so headless Chromium prints 1:1.
            sb.Append("<style>@page{size:").Append(Px(dashboard.Width)).Append(' ').Append(Px(dashboard.Height))
                .Append(";margin:0}</style>");
        }
        sb.Append("</head><body>");
        sb.Append("<div class=\"stage\">");

        if (navigation && list.Count > 1)
        {
            sb.Append("<nav class=\"dash-nav\">");
            foreach (var canvas in list)
            {
                sb.Append("<button type=\"button\" data-target=\"").Append(E(canvas.Id)).Append('"');
                if (canvas.Id == start.Id) sb.Append(" class=\"active\"");
                sb.Append('>').Append(E(DisplayName(canvas))).Append("</button>");
            }
            sb.Append("</nav>");
        }

        foreach (var canvas in list)
        {
            var active = canvas.Id == start.Id;
            sb.Append("<section class=\"canvas").Append(active ? " active" : "").Append('"')
                .Append(" id=\"c-").Append(E(canvas.Id)).Append('"')
                .Append(" data-canvas=\"").Append(E(canvas.Id)).Append('"')
                .Append(" style=\"width:").Append(Px(dashboard.Width))
                .Append(";height:").Append(Px(dashboard.Height))
                .Append(";background:").Append(CanvasBackground(dashboard)).Append("\">");

            foreach (var card in canvas.Cards.OrderBy(c => c.Z).ThenBy(c => c.Y))
            {
                var cardData = data(canvas, card);
                var linked = navigation && !string.IsNullOrWhiteSpace(card.LinkCanvasId) &&
                             list.Any(c => string.Equals(c.Id, card.LinkCanvasId, StringComparison.OrdinalIgnoreCase));
                sb.Append(CardHtml(card, cardData, images, linked));
            }

            sb.Append("</section>");
        }

        sb.Append("</div>");
        if (navigation && list.Count > 1) sb.Append(NavScript);
        sb.Append("</body></html>");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- cards

    private static string CardHtml(DashboardCard card, DashboardCardData? data,
        IReadOnlyDictionary<string, string> images, bool linked)
    {
        var sb = new StringBuilder();
        var padding = Math.Clamp(card.Padding, 0, 64);
        var style = new StringBuilder();
        style.Append("left:").Append(Px(card.X)).Append(';');
        style.Append("top:").Append(Px(card.Y)).Append(';');
        style.Append("width:").Append(Px(Math.Max(card.W, 40))).Append(';');
        style.Append("height:").Append(Px(Math.Max(card.H, 30))).Append(';');
        style.Append("z-index:").Append(card.Z.ToString(CultureInfo.InvariantCulture)).Append(';');
        if (card.Transparent) style.Append("background:transparent;");
        else style.Append("background:").Append(CardBackground(card)).Append(';');
        var borderMode = (card.BorderMode ?? "").Trim().ToLowerInvariant();
        var hasBorder = borderMode is "theme" or "primary" or "custom" ||
                        (borderMode.Length == 0 && !string.IsNullOrWhiteSpace(card.BorderColor));
        if (hasBorder)
        {
            var borderColor = borderMode switch
            {
                "theme" => "#e5e7eb",
                "primary" => "#009688",
                _ => Color(card.BorderColor, "#e5e7eb")
            };
            style.Append("border:1px solid ").Append(borderColor).Append(';');
        }
        style.Append("border-radius:").Append(Px(Math.Clamp(card.CornerRadius, 0, 48))).Append(';');
        if (card.Shadow) style.Append("box-shadow:0 6px 18px rgba(15,23,42,.08);");
        var font = CardFontFamily(card);
        if (font is not null) style.Append("font-family:").Append(font).Append(';');
        if (linked) style.Append("cursor:pointer;");

        sb.Append("<div class=\"card").Append(linked ? " linked" : "").Append('"');
        sb.Append(" style=\"").Append(style).Append('"');
        if (linked)
        {
            sb.Append(" onclick=\"showCanvas('").Append(E(card.LinkCanvasId)).Append("')\"");
            sb.Append(" title=\"点击查看下一张画布\"");
        }
        sb.Append('>');

        sb.Append("<div class=\"card-inner\" style=\"padding:").Append(Px(padding)).Append("\">");
        if (!string.IsNullOrWhiteSpace(card.Title))
        {
            var titleAlign = NormalizeAlign(card.TitleAlign);
            sb.Append("<div class=\"card-title\"");
            if (titleAlign != "left") sb.Append(" style=\"text-align:").Append(titleAlign).Append("\"");
            sb.Append('>').Append(E(card.Title)).Append("</div>");
        }

        var bodyHeight = card.H - padding * 2 - (string.IsNullOrWhiteSpace(card.Title) ? 0 : 30);
        var bodyWidth = card.W - padding * 2;
        sb.Append("<div class=\"card-body\">");
        sb.Append(CardBody(card, data, images, bodyWidth, bodyHeight));
        sb.Append("</div></div></div>");
        return sb.ToString();
    }

    private static string CardBody(DashboardCard card, DashboardCardData? data,
        IReadOnlyDictionary<string, string> images, double width, double height)
    {
        if (!string.IsNullOrWhiteSpace(data?.Error))
            return "<div class=\"card-error\">" + E(data!.Error) + "</div>";

        switch ((card.Type ?? "metric").ToLowerInvariant())
        {
            case "metric":
                return MetricBody(card, data?.Metric);
            case "chart":
                return ChartSvg(card, data?.Metric, width, height);
            case "table":
                return TableBody(card, data?.Table);
            case "text":
                return TextBody(card, data?.Placeholders);
            case "image":
                return ImageBody(card, images);
            case "param":
                return ParamBody(card, data?.ParamValue);
            default:
                return "<div class=\"card-error\">未知卡片类型</div>";
        }
    }

    private static string MetricBody(DashboardCard card, DashboardMetricData? data)
    {
        var value = data?.Display;
        if (string.IsNullOrWhiteSpace(value)) value = "—";
        var align = (card.Align ?? "left").ToLowerInvariant() is "center" or "right" ? card.Align!.ToLowerInvariant() : "left";
        var sb = new StringBuilder();
        sb.Append("<div class=\"metric\" style=\"align-items:").Append(align switch
        {
            "center" => "center",
            "right" => "flex-end",
            _ => "flex-start"
        }).Append(";text-align:").Append(align).Append("\">");
        sb.Append("<div class=\"metric-value\" style=\"font-size:").Append(Px(Math.Clamp(card.ValueSize, 16, 160)))
            .Append(";color:").Append(CardTextColor(card, "#0f172a", "#111827")).Append("\">")
            .Append(E(card.Prefix)).Append(E(value)).Append(E(card.Suffix)).Append("</div>");
        if (!string.IsNullOrWhiteSpace(data?.Unit))
            sb.Append("<div class=\"metric-unit\">").Append(E(data!.Unit)).Append("</div>");
        sb.Append("</div>");
        return sb.ToString();
    }

    private static readonly Regex PlaceholderPattern =
        new(@"\{\{\s*([A-Za-z0-9_.\-]{1,40})\s*\}\}", RegexOptions.Compiled);

    /// <summary>Exports are static, so a parameter input renders as "label + current value".</summary>
    private static string ParamBody(DashboardCard card, string? value)
    {
        var label = string.IsNullOrWhiteSpace(card.ParamLabel)
            ? (card.ParamName ?? "参数")
            : card.ParamLabel!.Trim();
        var values = SqlText.MultiValues(value);
        var shown = values.Count == 0 ? "—" : string.Join("、", values);
        return "<div style=\"display:flex;flex-direction:column;justify-content:center;height:100%;gap:6px;\">" +
               "<div style=\"font-size:12px;opacity:0.65;\">" + E(label) + "</div>" +
               "<div style=\"font-size:20px;font-weight:600;\">" + E(shown) + "</div></div>";
    }

    private static string TextBody(DashboardCard card, IReadOnlyDictionary<string, string>? placeholders)
    {
        var align = (card.Align ?? "left").ToLowerInvariant() is "center" or "right" ? card.Align!.ToLowerInvariant() : "left";
        var text = PlaceholderPattern.Replace(card.Text ?? "",
            m => placeholders is not null && placeholders.TryGetValue(m.Groups[1].Value, out var value)
                ? value
                : m.Value);

        var sb = new StringBuilder();
        sb.Append("<div class=\"text-card\" style=\"font-size:").Append(Px(Math.Clamp(card.FontSize, 9, 96)))
            .Append(";color:").Append(CardTextColor(card, "#111827", "#111827"))
            .Append(";text-align:").Append(align)
            .Append(";font-weight:").Append(card.Bold ? "700" : "400")
            .Append(";font-style:").Append(card.Italic ? "italic" : "normal")
            .Append("\">").Append(E(text)).Append("</div>");
        return sb.ToString();
    }

    private static string ImageBody(DashboardCard card, IReadOnlyDictionary<string, string> images)
    {
        var name = card.ImageName ?? "";
        if (name.Length == 0 || !images.TryGetValue(name, out var uri) || string.IsNullOrWhiteSpace(uri))
            return "<div class=\"image-empty\">未选择图片</div>";
        var fit = card.Fit?.ToLowerInvariant() == "contain" ? "contain" : "cover";
        return "<img class=\"card-image\" style=\"object-fit:" + fit + "\" src=\"" + E(uri) + "\" alt=\"" + E(card.Title) + "\">";
    }

    private static string TableBody(DashboardCard card, DashboardTableData? data)
    {
        if (data is null) return "<div class=\"card-empty\">暂无数据</div>";
        if (data.Layout is not null)
        {
            var layoutRows = data.Layout.Rows.Count == 0
                ? "<div class=\"card-empty\">暂无数据</div>"
                : ReportStudio.Rendering.ReportTableHtmlRenderer.Render(data.Layout);
            var layoutSb = new StringBuilder(layoutRows);
            AppendTableNote(layoutSb, data);
            return layoutSb.ToString();
        }
        if (data.Columns.Count == 0) return "<div class=\"card-empty\">暂无数据</div>";
        var hidden = new HashSet<string>(
            (card.HiddenColumns ?? new List<string>())
                .Select(name => (name ?? "").Trim())
                .Where(name => name.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        var visible = new List<int>();
        for (var c = 0; c < data.Columns.Count; c++)
        {
            if (!hidden.Contains(data.Columns[c])) visible.Add(c);
        }
        if (visible.Count == 0) return "<div class=\"card-empty\">暂无数据</div>";
        var align = NormalizeAlign(card.CellAlign);
        var alignStyle = align == "left" ? null : "text-align:" + align;
        var sb = new StringBuilder();
        sb.Append("<div class=\"table-wrap\"><table style=\"font-size:").Append(Px(Math.Clamp(card.FontSize, 9, 24))).Append("\">");

        // Column widths (per table definition) let a wide table stay readable.
        if (visible.Any(c => data.Widths.ElementAtOrDefault(c) is > 0))
        {
            sb.Append("<colgroup>");
            foreach (var c in visible)
            {
                var width = data.Widths.ElementAtOrDefault(c);
                sb.Append("<col").Append(width is > 0 ? $" style=\"width:{width.Value}px\"" : "").Append(" />");
            }
            sb.Append("</colgroup>");
        }

        sb.Append("<thead><tr>");
        for (var vi = 0; vi < visible.Count; vi++)
        {
            var c = visible[vi];
            var styles = new List<string>();
            if (alignStyle is not null) styles.Add(alignStyle);
            if (vi < data.FreezeColumns)
            {
                styles.Add("position:sticky");
                styles.Add("left:" + N(FrozenOffset(visible, data, vi)) + "px");
                styles.Add("z-index:3");
                styles.Add("background:#f8fafc");
            }
            sb.Append("<th");
            if (styles.Count > 0) sb.Append(" style=\"").Append(string.Join(';', styles)).Append('"');
            sb.Append('>').Append(E(data.Columns[c])).Append("</th>");
        }
        sb.Append("</tr></thead><tbody>");
        for (var r = 0; r < data.Rows.Count; r++)
        {
            var row = data.Rows[r];
            var colors = r < data.Colors.Count ? data.Colors[r] : null;
            var isSummary = r == data.SummaryRowIndex;
            sb.Append("<tr");
            if (isSummary)
            {
                sb.Append(" class=\"summary-row\"");
                if (data.SummaryRowBold) sb.Append(" style=\"font-weight:600\"");
            }
            sb.Append('>');
            for (var vi = 0; vi < visible.Count; vi++)
            {
                var c = visible[vi];
                var value = c < row.Count ? row[c] : "";
                var color = colors is not null && c < colors.Count ? colors[c] : null;
                var styles = new List<string>();
                if (alignStyle is not null) styles.Add(alignStyle);
                if (!string.IsNullOrWhiteSpace(color)) styles.Add("color:#" + E(color));
                if (vi < data.FreezeColumns)
                {
                    styles.Add("position:sticky");
                    styles.Add("left:" + N(FrozenOffset(visible, data, vi)) + "px");
                    styles.Add("z-index:2");
                    styles.Add("background:#fff");
                }
                sb.Append("<td");
                if (styles.Count > 0) sb.Append(" style=\"").Append(string.Join(';', styles)).Append('"');
                sb.Append('>').Append(E(value)).Append("</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table></div>");
        AppendTableNote(sb, data);
        return sb.ToString();
    }

    private static void AppendTableNote(StringBuilder sb, DashboardTableData data)
    {
        if (!data.Truncated) return;
        var summaryCount = data.SummaryRowIndex >= 0 ? 1 : 0;
        var totalData = data.DataRowCount > 0
            ? data.DataRowCount
            : Math.Max(0, data.TotalRows - summaryCount);
        var displayed = data.DisplayedDataRows > 0
            ? data.DisplayedDataRows
            : Math.Max(0, data.Rows.Count - summaryCount);
        var from = data.StartRow > 0 ? data.StartRow : 1;
        if (displayed > 0)
            sb.Append("<div class=\"table-note\">共 ").Append(totalData).Append(" 行数据，显示第 ")
                .Append(from).Append("–").Append(from + displayed - 1).Append(" 行</div>");
        else
            sb.Append("<div class=\"table-note\">共 ").Append(totalData).Append(" 行数据，起始行 ")
                .Append(from).Append(" 超出范围</div>");
    }

    // ---------------------------------------------------------------- charts

    private static string ChartSvg(DashboardCard card, DashboardMetricData? data, double width, double height)
    {
        var hasValues = data is not null &&
                        (data.Values.Count > 0 ||
                         (data.Series?.Any(series => series.Values.Count > 0) ?? false));
        if (data is null || !hasValues)
            return "<div class=\"card-empty\">暂无数据</div>";
        if (width < 60 || height < 50)
            return "<div class=\"card-empty\">卡片太小</div>";

        var type = ReportStudio.Charts.ChartRegistry.Normalize(card.ChartType);
        var multi = HasMultipleSeries(data);
        return type switch
        {
            "pie" => PieSvg(card, data, width, height, 0),
            "donut" => PieSvg(card, data, width, height, 0.56),
            "line" => multi ? MultiLineSvg(card, data, width, height, false) : LineSvg(card, data, width, height, false),
            "area" => multi ? MultiLineSvg(card, data, width, height, true) : LineSvg(card, data, width, height, true),
            "barh" => multi ? MultiBarHSvg(card, data, width, height) : BarHSvg(card, data, width, height),
            "scatter" => PointSvg(card, data, width, height, false),
            "bubble" => PointSvg(card, data, width, height, true),
            "waterfall" => WaterfallSvg(card, data, width, height),
            "funnel" => FunnelSvg(card, data, width, height),
            "gauge" => GaugeSvg(card, data, width, height),
            "treemap" => TreemapSvg(card, data, width, height),
            "heatmap" => HeatmapSvg(card, data, width, height),
            _ => multi ? MultiBarSvg(card, data, width, height) : BarSvg(card, data, width, height)
        };
    }

    private sealed record SeriesLegendEntry(double X, double Y, string Color, string Label);
    private sealed record SeriesLegendBox(List<SeriesLegendEntry> Entries, double Height, double Width, string Position, LegendOffsets Offsets);

    private static bool HasMultipleSeries(DashboardMetricData data) =>
        data.Series is { Count: > 1 };

    /// <summary>First series uses the card's main colour; subsequent series follow the palette.</summary>
    private static string SeriesColor(DashboardCard card, int index)
    {
        var fallback = index == 0 ? ChartColor(card) : Palette[index % Palette.Length];
        if (index >= 0 && index < (card.SeriesColors?.Count ?? 0) &&
            !string.IsNullOrWhiteSpace(card.SeriesColors![index]))
            return Color(card.SeriesColors[index], fallback);
        return fallback;
    }

    private static SeriesLegendBox BuildSeriesLegend(DashboardCard card,
        IReadOnlyList<DashboardSeriesData> series, double width, double height)
    {
        var position = NormalizeLegendPosition(card.LegendPosition, "top");
        var offsets = LegendOffsetParser.Resolve(card.LegendOffsetSpec, card.LegendOffset);
        var entries = new List<SeriesLegendEntry>();
        if (!card.ShowLegend || width < 20 || series.Count == 0)
            return new SeriesLegendBox(entries, 0, 0, position, offsets);

        const double gap = 8;
        if (position is "left" or "right")
        {
            var maxWidth = 20d;
            for (var i = 0; i < series.Count; i++)
            {
                var name = string.IsNullOrWhiteSpace(series[i].Name) ? $"系列{i + 1}" : series[i].Name.Trim();
                var itemWidth = 16 + Math.Min(name.Length, 12) * 6.5;
                maxWidth = Math.Max(maxWidth, itemWidth);
            }
            var x = position == "left" ? offsets.Left : Math.Max(offsets.Left, width - offsets.Right - maxWidth);
            var availableHeight = Math.Max(20, height - offsets.Top - offsets.Bottom);
            var sideRowHeight = Math.Min(16, Math.Max(8, availableHeight / Math.Max(series.Count, 1)));
            for (var i = 0; i < series.Count; i++)
            {
                var name = string.IsNullOrWhiteSpace(series[i].Name) ? $"系列{i + 1}" : series[i].Name.Trim();
                entries.Add(new SeriesLegendEntry(x, offsets.Top + i * sideRowHeight, SeriesColor(card, i), Trim(name, 12)));
            }
            return new SeriesLegendBox(entries, entries.Count * sideRowHeight, maxWidth, position, offsets);
        }

        const double rowHeight = 16;
        var maxLineWidth = Math.Max(40, width - offsets.Left - offsets.Right);
        var cursorX = offsets.Left;
        var row = 0;
        var placed = new List<(double X, int Row, string Color, string Label)>();
        for (var i = 0; i < series.Count; i++)
        {
            var name = string.IsNullOrWhiteSpace(series[i].Name) ? $"系列{i + 1}" : series[i].Name.Trim();
            var itemWidth = 16 + Math.Min(name.Length, 12) * 6.5;
            if (cursorX > offsets.Left && cursorX + itemWidth - gap > offsets.Left + maxLineWidth)
            {
                row++;
                cursorX = offsets.Left;
            }
            placed.Add((cursorX, row, SeriesColor(card, i), Trim(name, 12)));
            cursorX += itemWidth + gap;
        }
        var legendHeight = (row + 1) * rowHeight;
        var baseY = position == "bottom" ? height - offsets.Bottom - legendHeight : offsets.Top;
        foreach (var item in placed)
            entries.Add(new SeriesLegendEntry(item.X, baseY + item.Row * rowHeight, item.Color, item.Label));
        return new SeriesLegendBox(entries, legendHeight, maxLineWidth, position, offsets);
    }

    private static (double Left, double Top, double Width, double Height) LegendPlotArea(
        double width, double height, double left, double right, double top, double bottom, SeriesLegendBox legend)
    {
        if (legend.Entries.Count > 0)
        {
            switch (legend.Position)
            {
                case "top":
                    top += legend.Height + legend.Offsets.Top + 2;
                    break;
                case "bottom":
                    bottom += legend.Height + legend.Offsets.Bottom + 4;
                    break;
                case "left":
                    left += legend.Width + legend.Offsets.Left + 4;
                    break;
                case "right":
                    right += legend.Width + legend.Offsets.Right + 4;
                    break;
            }
        }
        return (left, top, Math.Max(1, width - left - right), Math.Max(1, height - top - bottom));
    }

    private static void AppendSeriesLegend(StringBuilder sb, SeriesLegendBox legend)
    {
        foreach (var item in legend.Entries)
        {
            sb.Append("<rect x=\"").Append(N(item.X)).Append("\" y=\"").Append(N(item.Y))
                .Append("\" width=\"9\" height=\"9\" rx=\"2\" fill=\"").Append(item.Color).Append("\"></rect>");
            sb.Append("<text x=\"").Append(N(item.X + 13)).Append("\" y=\"").Append(N(item.Y + 9))
                .Append("\" class=\"chart-legend\">").Append(E(item.Label)).Append("</text>");
        }
    }

    private static double MultiSeriesMax(IReadOnlyList<DashboardSeriesData> series)
    {
        var max = 0d;
        foreach (var item in series)
        {
            foreach (var value in item.Values)
                max = Math.Max(max, value);
        }
        return max > 0 ? max : 1;
    }

    private static string SeriesDisplayName(DashboardSeriesData series, int index) =>
        string.IsNullOrWhiteSpace(series.Name) ? $"系列{index + 1}" : series.Name.Trim();

    /// <summary>Smooth Catmull-Rom style cubic Bezier path through the supplied points.</summary>
    private static string SmoothPath(IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count == 0) return "";
        if (points.Count == 1) return $"M{N(points[0].X)},{N(points[0].Y)}";
        var sb = new StringBuilder();
        sb.Append('M').Append(N(points[0].X)).Append(',').Append(N(points[0].Y));
        for (var i = 0; i < points.Count - 1; i++)
        {
            var p0 = i > 0 ? points[i - 1] : points[i];
            var p1 = points[i];
            var p2 = points[i + 1];
            var p3 = i + 2 < points.Count ? points[i + 2] : p2;
            var c1x = p1.X + (p2.X - p0.X) / 6;
            var c1y = p1.Y + (p2.Y - p0.Y) / 6;
            var c2x = p2.X - (p3.X - p1.X) / 6;
            var c2y = p2.Y - (p3.Y - p1.Y) / 6;
            sb.Append(" C").Append(N(c1x)).Append(',').Append(N(c1y))
                .Append(' ').Append(N(c2x)).Append(',').Append(N(c2y))
                .Append(' ').Append(N(p2.X)).Append(',').Append(N(p2.Y));
        }
        return sb.ToString();
    }

    private static string MultiBarSvg(DashboardCard card, DashboardMetricData data, double width, double height)
    {
        var series = data.Series;
        var legend = BuildSeriesLegend(card, series, width, height);
        var (left, top, plotW, plotH) = LegendPlotArea(width, height, 48, 12, 10, 30, legend);
        if (plotW <= 10 || plotH <= 10) return "";

        var n = Math.Max(data.Categories.Count, series.Max(item => item.Values.Count));
        if (n == 0) return "<div class=\"card-empty\">暂无数据</div>";
        var max = MultiSeriesMax(series);
        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");
        AppendGrid(sb, left, top, plotW, plotH, max);

        var slot = plotW / n;
        var groupWidth = Math.Max(1, slot * 0.8);
        var gap = Math.Min(2, slot * 0.04);
        var barWidth = Math.Max(1, (groupWidth - gap * (series.Count - 1)) / series.Count);
        for (var i = 0; i < n; i++)
        {
            var category = data.Categories.ElementAtOrDefault(i) ?? "";
            var groupX = left + slot * i + (slot - groupWidth) / 2;
            for (var s = 0; s < series.Count; s++)
            {
                var item = series[s];
                var value = Math.Max(item.Values.ElementAtOrDefault(i), 0);
                var label = item.ValueLabels.ElementAtOrDefault(i) ?? "";
                var barHeight = max <= 0 ? 0 : value / max * plotH;
                var x = groupX + s * (barWidth + gap);
                var y = top + plotH - barHeight;
                sb.Append("<rect x=\"").Append(N(x)).Append("\" y=\"").Append(N(y))
                    .Append("\" width=\"").Append(N(barWidth)).Append("\" height=\"").Append(N(Math.Max(barHeight, 0)))
                    .Append("\" rx=\"3\" fill=\"").Append(SeriesColor(card, s)).Append("\"><title>")
                    .Append(E(category)).Append(" · ").Append(E(SeriesDisplayName(item, s))).Append(": ")
                    .Append(E(label)).Append("</title></rect>");
                if (card.ShowValues && label.Length > 0)
                {
                    sb.Append("<text x=\"").Append(N(x + barWidth / 2)).Append("\" y=\"").Append(N(y - 4))
                        .Append("\" class=\"chart-value\" text-anchor=\"middle\">")
                        .Append(E(label)).Append("</text>");
                }
            }
        }

        AppendXLabels(sb, data.Categories, left, top + plotH + 16, plotW, n, card.XAxisSkip);
        AppendSeriesLegend(sb, legend);
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string MultiBarHSvg(DashboardCard card, DashboardMetricData data, double width, double height)
    {
        var series = data.Series;
        var legend = BuildSeriesLegend(card, series, width, height);
        var (left, top, plotW, plotH) = LegendPlotArea(width, height, 78, 44, 8, 8, legend);
        if (plotW <= 10 || plotH <= 10) return "";

        var n = Math.Max(data.Categories.Count, series.Max(item => item.Values.Count));
        if (n == 0) return "<div class=\"card-empty\">暂无数据</div>";
        var max = MultiSeriesMax(series);
        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");

        for (var i = 0; i <= 4; i++)
        {
            var x = left + plotW * i / 4;
            sb.Append("<line x1=\"").Append(N(x)).Append("\" y1=\"").Append(N(top))
                .Append("\" x2=\"").Append(N(x)).Append("\" y2=\"").Append(N(top + plotH))
                .Append("\" stroke=\"#e5e7eb\" stroke-width=\"1\"></line>");
        }

        var rowSlot = plotH / n;
        var groupHeight = Math.Max(1, rowSlot * 0.78);
        var gap = Math.Min(2, rowSlot * 0.04);
        var barHeight = Math.Max(1, (groupHeight - gap * (series.Count - 1)) / series.Count);
        for (var i = 0; i < n; i++)
        {
            var category = data.Categories.ElementAtOrDefault(i) ?? "";
            var rowTop = top + rowSlot * i;
            var groupTop = rowTop + (rowSlot - groupHeight) / 2;
            sb.Append("<text x=\"").Append(N(left - 6)).Append("\" y=\"").Append(N(rowTop + rowSlot / 2 + 3.5))
                .Append("\" class=\"chart-axis\" text-anchor=\"end\">")
                .Append(E(Trim(category, 10))).Append("</text>");
            for (var s = 0; s < series.Count; s++)
            {
                var item = series[s];
                var value = Math.Max(item.Values.ElementAtOrDefault(i), 0);
                var label = item.ValueLabels.ElementAtOrDefault(i) ?? "";
                var barWidth = value / max * plotW;
                var y = groupTop + s * (barHeight + gap);
                sb.Append("<rect x=\"").Append(N(left)).Append("\" y=\"").Append(N(y))
                    .Append("\" width=\"").Append(N(Math.Max(barWidth, 0))).Append("\" height=\"").Append(N(barHeight))
                    .Append("\" rx=\"3\" fill=\"").Append(SeriesColor(card, s)).Append("\"><title>")
                    .Append(E(category)).Append(" · ").Append(E(SeriesDisplayName(item, s))).Append(": ")
                    .Append(E(label)).Append("</title></rect>");
                if (card.ShowValues && label.Length > 0)
                {
                    sb.Append("<text x=\"").Append(N(left + barWidth + 5))
                        .Append("\" y=\"").Append(N(y + barHeight / 2 + 3.5))
                        .Append("\" class=\"chart-value\">").Append(E(label)).Append("</text>");
                }
            }
        }

        AppendSeriesLegend(sb, legend);
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string MultiLineSvg(DashboardCard card, DashboardMetricData data, double width, double height, bool area)
    {
        var series = data.Series;
        var legend = BuildSeriesLegend(card, series, width, height);
        var (left, top, plotW, plotH) = LegendPlotArea(width, height, 48, 12, 10, 30, legend);
        if (plotW <= 10 || plotH <= 10) return "";

        var n = Math.Max(data.Categories.Count, series.Max(item => item.Values.Count));
        if (n == 0) return "<div class=\"card-empty\">暂无数据</div>";
        var max = MultiSeriesMax(series);
        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");
        AppendGrid(sb, left, top, plotW, plotH, max);

        for (var s = 0; s < series.Count; s++)
        {
            var item = series[s];
            var color = SeriesColor(card, s);
            var name = SeriesDisplayName(item, s);
            var points = new List<(double X, double Y)>();
            for (var i = 0; i < n; i++)
            {
                var value = Math.Max(item.Values.ElementAtOrDefault(i), 0);
                var x = left + (n == 1 ? plotW / 2 : plotW * i / (n - 1));
                var y = top + plotH - value / max * plotH;
                points.Add((x, y));
            }
            var poly = string.Join(" ", points.Select(point => N(point.X) + "," + N(point.Y)));
            var smooth = SmoothPath(points);
            if (area)
            {
                var baseline = top + plotH;
                if (card.SmoothLine)
                {
                    sb.Append("<path d=\"").Append(smooth)
                        .Append(" L").Append(N(points[^1].X)).Append(',').Append(N(baseline))
                        .Append(" L").Append(N(points[0].X)).Append(',').Append(N(baseline))
                        .Append(" Z\" fill=\"").Append(color).Append("\" fill-opacity=\".12\"></path>");
                }
                else
                {
                    sb.Append("<polygon points=\"").Append(N(points[0].X)).Append(',').Append(N(baseline))
                        .Append(' ').Append(poly)
                        .Append(' ').Append(N(points[^1].X)).Append(',').Append(N(baseline))
                        .Append("\" fill=\"").Append(color).Append("\" fill-opacity=\".12\"></polygon>");
                }
            }
            if (card.SmoothLine)
                sb.Append("<path d=\"").Append(smooth).Append("\" fill=\"none\" stroke=\"")
                    .Append(color).Append("\" stroke-width=\"2.4\" stroke-linejoin=\"round\" stroke-linecap=\"round\"></path>");
            else
                sb.Append("<polyline points=\"").Append(poly).Append("\" fill=\"none\" stroke=\"")
                    .Append(color).Append("\" stroke-width=\"2.4\" stroke-linejoin=\"round\" stroke-linecap=\"round\"></polyline>");
            for (var i = 0; i < points.Count; i++)
            {
                var category = data.Categories.ElementAtOrDefault(i) ?? "";
                var label = item.ValueLabels.ElementAtOrDefault(i) ?? "";
                sb.Append("<circle cx=\"").Append(N(points[i].X)).Append("\" cy=\"").Append(N(points[i].Y))
                    .Append("\" r=\"3.2\" fill=\"#fff\" stroke=\"").Append(color).Append("\" stroke-width=\"2\"><title>")
                    .Append(E(category)).Append(" · ").Append(E(name)).Append(": ").Append(E(label))
                    .Append("</title></circle>");
                if (card.ShowValues && label.Length > 0)
                {
                    sb.Append("<text x=\"").Append(N(points[i].X)).Append("\" y=\"").Append(N(points[i].Y - 8))
                        .Append("\" class=\"chart-value\" text-anchor=\"middle\">")
                        .Append(E(label)).Append("</text>");
                }
            }
        }

        AppendXLabels(sb, data.Categories, left, top + plotH + 16, plotW, n, card.XAxisSkip);
        AppendSeriesLegend(sb, legend);
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string BarSvg(DashboardCard card, DashboardMetricData data, double width, double height)
    {
        var (left, top, plotW, plotH) = PlotArea(width, height);
        if (plotW <= 10 || plotH <= 10) return "";

        var values = data.Values;
        var max = Math.Max(values.Max(), 0);
        if (max <= 0) max = 1;
        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");

        AppendGrid(sb, left, top, plotW, plotH, max);

        var n = values.Count;
        var slot = plotW / n;
        var barWidth = Math.Max(2, slot * 0.62);
        var color = ChartColor(card);
        for (var i = 0; i < n; i++)
        {
            var value = Math.Max(values[i], 0);
            var barHeight = max <= 0 ? 0 : value / max * plotH;
            var x = left + slot * i + (slot - barWidth) / 2;
            var y = top + plotH - barHeight;
            sb.Append("<rect x=\"").Append(N(x)).Append("\" y=\"").Append(N(y))
                .Append("\" width=\"").Append(N(barWidth)).Append("\" height=\"").Append(N(Math.Max(barHeight, 0)))
                .Append("\" rx=\"3\" fill=\"").Append(color).Append("\"><title>")
                .Append(E(data.Categories.ElementAtOrDefault(i))).Append(": ")
                .Append(E(data.ValueLabels.ElementAtOrDefault(i))).Append("</title></rect>");
            if (card.ShowValues)
            {
                sb.Append("<text x=\"").Append(N(x + barWidth / 2)).Append("\" y=\"").Append(N(y - 4))
                    .Append("\" class=\"chart-value\" text-anchor=\"middle\">")
                    .Append(E(data.ValueLabels.ElementAtOrDefault(i))).Append("</text>");
            }
        }

        AppendXLabels(sb, data.Categories, left, top + plotH + 16, plotW, n, card.XAxisSkip);
        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>Horizontal bars: category labels sit on the left, values grow to the right.</summary>
    private static string BarHSvg(DashboardCard card, DashboardMetricData data, double width, double height)
    {
        var values = data.Values;
        var n = values.Count;
        if (n == 0) return "";
        var max = Math.Max(values.Max(), 0);
        if (max <= 0) max = 1;

        const double left = 78;
        const double right = 44;
        const double top = 8;
        const double bottom = 8;
        var plotW = width - left - right;
        var plotH = height - top - bottom;
        if (plotW <= 10 || plotH <= 10) return "";

        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");

        for (var i = 0; i <= 4; i++)
        {
            var x = left + plotW * i / 4;
            sb.Append("<line x1=\"").Append(N(x)).Append("\" y1=\"").Append(N(top))
                .Append("\" x2=\"").Append(N(x)).Append("\" y2=\"").Append(N(top + plotH))
                .Append("\" stroke=\"#e5e7eb\" stroke-width=\"1\"></line>");
        }

        var slot = plotH / n;
        var barHeight = Math.Max(4, slot * 0.62);
        var color = ChartColor(card);
        for (var i = 0; i < n; i++)
        {
            var value = Math.Max(values[i], 0);
            var barWidth = value / max * plotW;
            var y = top + slot * i + (slot - barHeight) / 2;
            sb.Append("<rect x=\"").Append(N(left)).Append("\" y=\"").Append(N(y))
                .Append("\" width=\"").Append(N(Math.Max(barWidth, 0))).Append("\" height=\"").Append(N(barHeight))
                .Append("\" rx=\"3\" fill=\"").Append(color).Append("\"><title>")
                .Append(E(data.Categories.ElementAtOrDefault(i))).Append(": ")
                .Append(E(data.ValueLabels.ElementAtOrDefault(i))).Append("</title></rect>");

            sb.Append("<text x=\"").Append(N(left - 6)).Append("\" y=\"").Append(N(y + barHeight / 2 + 3.5))
                .Append("\" class=\"chart-axis\" text-anchor=\"end\">")
                .Append(E(Trim(data.Categories.ElementAtOrDefault(i) ?? "", 10))).Append("</text>");

            if (card.ShowValues)
            {
                sb.Append("<text x=\"").Append(N(left + barWidth + 5)).Append("\" y=\"").Append(N(y + barHeight / 2 + 3.5))
                    .Append("\" class=\"chart-value\">")
                    .Append(E(data.ValueLabels.ElementAtOrDefault(i))).Append("</text>");
            }
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>Scatter / bubble plot: points come from the card's table columns.</summary>
    private static string PointSvg(DashboardCard card, DashboardMetricData data, double width, double height,
        bool bubble)
    {
        var points = data.Points ?? new List<DashboardPointData>();
        if (points.Count == 0) return "<div class=\"card-empty\">暂无数据</div>";

        var (left, top, plotW, plotH) = PlotArea(width, height);
        if (plotW <= 20 || plotH <= 20) return "";

        var minX = points.Min(p => p.X);
        var maxX = points.Max(p => p.X);
        var minY = Math.Min(points.Min(p => p.Y), 0);
        var maxY = Math.Max(points.Max(p => p.Y), 0);
        if (maxX - minX < 1e-9) maxX = minX + 1;
        if (maxY - minY < 1e-9) maxY = minY + 1;

        var maxSize = bubble ? points.Max(p => p.Size) : 0;
        var minSize = bubble ? points.Where(p => p.Size > 0).Select(p => p.Size).DefaultIfEmpty(0).Min() : 0;

        var color = ChartColor(card);
        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");

        for (var i = 0; i <= 4; i++)
        {
            var y = top + plotH * i / 4;
            var value = maxY - (maxY - minY) * i / 4;
            sb.Append("<line x1=\"").Append(N(left)).Append("\" y1=\"").Append(N(y))
                .Append("\" x2=\"").Append(N(left + plotW)).Append("\" y2=\"").Append(N(y))
                .Append("\" stroke=\"#e5e7eb\" stroke-width=\"1\"></line>");
            sb.Append("<text x=\"").Append(N(left - 6)).Append("\" y=\"").Append(N(y + 4))
                .Append("\" class=\"chart-axis\" text-anchor=\"end\">").Append(E(FormatValue(value))).Append("</text>");
        }

        for (var i = 0; i <= 4; i++)
        {
            var x = left + plotW * i / 4;
            var value = minX + (maxX - minX) * i / 4;
            sb.Append("<text x=\"").Append(N(x)).Append("\" y=\"").Append(N(top + plotH + 16))
                .Append("\" class=\"chart-axis\" text-anchor=\"middle\">").Append(E(FormatValue(value))).Append("</text>");
        }

        foreach (var point in points)
        {
            var cx = left + (point.X - minX) / (maxX - minX) * plotW;
            var cy = top + plotH - (point.Y - minY) / (maxY - minY) * plotH;
            var radius = 4.0;
            if (bubble)
            {
                var range = Math.Max(maxSize - minSize, 1e-9);
                radius = point.Size <= 0 ? 4 : 5 + 15 * Math.Sqrt((point.Size - minSize) / range);
            }
            sb.Append("<circle cx=\"").Append(N(cx)).Append("\" cy=\"").Append(N(cy))
                .Append("\" r=\"").Append(N(radius)).Append("\" fill=\"").Append(color)
                .Append("\" fill-opacity=\"0.68\" stroke=\"").Append(color).Append("\" stroke-width=\"1\">")
                .Append("<title>").Append(E(point.Label)).Append(" — ")
                .Append(E(data.XAxis ?? "X")).Append(": ").Append(E(FormatValue(point.X)))
                .Append(", ").Append(E(data.YAxis ?? "Y")).Append(": ").Append(E(FormatValue(point.Y)));
            if (bubble && !string.IsNullOrWhiteSpace(data.SizeAxis))
                sb.Append(", ").Append(E(data.SizeAxis!)).Append(": ").Append(E(FormatValue(point.Size)));
            sb.Append("</title></circle>");
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string LineSvg(DashboardCard card, DashboardMetricData data, double width, double height, bool area)
    {
        var (left, top, plotW, plotH) = PlotArea(width, height);
        if (plotW <= 10 || plotH <= 10) return "";

        var values = data.Values;
        var max = Math.Max(values.Max(), 0);
        if (max <= 0) max = 1;
        var n = values.Count;
        var color = ChartColor(card);

        var points = new List<(double X, double Y)>();
        for (var i = 0; i < n; i++)
        {
            var x = left + (n == 1 ? plotW / 2 : plotW * i / (n - 1));
            var y = top + plotH - Math.Max(values[i], 0) / max * plotH;
            points.Add((x, y));
        }

        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");
        AppendGrid(sb, left, top, plotW, plotH, max);

        var poly = string.Join(" ", points.Select(p => N(p.X) + "," + N(p.Y)));
        var smooth = SmoothPath(points);
        if (area)
        {
            var baseline = top + plotH;
            if (card.SmoothLine)
            {
                sb.Append("<path d=\"").Append(smooth)
                    .Append(" L").Append(N(points[^1].X)).Append(',').Append(N(baseline))
                    .Append(" L").Append(N(points[0].X)).Append(',').Append(N(baseline))
                    .Append(" Z\" fill=\"").Append(color).Append("\" fill-opacity=\".18\"></path>");
            }
            else
            {
                sb.Append("<polygon points=\"").Append(N(points[0].X)).Append(',').Append(N(baseline))
                    .Append(' ').Append(poly)
                    .Append(' ').Append(N(points[^1].X)).Append(',').Append(N(baseline))
                    .Append("\" fill=\"").Append(color).Append("\" fill-opacity=\".18\"></polygon>");
            }
        }
        if (card.SmoothLine)
            sb.Append("<path d=\"").Append(smooth).Append("\" fill=\"none\" stroke=\"")
                .Append(color).Append("\" stroke-width=\"2.4\" stroke-linejoin=\"round\" stroke-linecap=\"round\"></path>");
        else
            sb.Append("<polyline points=\"").Append(poly).Append("\" fill=\"none\" stroke=\"")
                .Append(color).Append("\" stroke-width=\"2.4\" stroke-linejoin=\"round\" stroke-linecap=\"round\"></polyline>");

        for (var i = 0; i < points.Count; i++)
        {
            sb.Append("<circle cx=\"").Append(N(points[i].X)).Append("\" cy=\"").Append(N(points[i].Y))
                .Append("\" r=\"3.2\" fill=\"#fff\" stroke=\"").Append(color).Append("\" stroke-width=\"2\"><title>")
                .Append(E(data.Categories.ElementAtOrDefault(i))).Append(": ")
                .Append(E(data.ValueLabels.ElementAtOrDefault(i))).Append("</title></circle>");
            if (card.ShowValues)
            {
                sb.Append("<text x=\"").Append(N(points[i].X)).Append("\" y=\"").Append(N(points[i].Y - 8))
                    .Append("\" class=\"chart-value\" text-anchor=\"middle\">")
                    .Append(E(data.ValueLabels.ElementAtOrDefault(i))).Append("</text>");
            }
        }

        AppendXLabels(sb, data.Categories, left, top + plotH + 16, plotW, n, card.XAxisSkip);
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string PieSvg(DashboardCard card, DashboardMetricData data, double width, double height,
        double innerRatio)
    {
        var items = new List<(string Label, double Value)>();
        for (var i = 0; i < data.Values.Count; i++)
        {
            if (data.Values[i] > 0)
                items.Add((data.Categories.ElementAtOrDefault(i) ?? $"项{i + 1}", data.Values[i]));
        }
        if (items.Count == 0) return "<div class=\"card-empty\">暂无数据</div>";

        if (items.Count > 8)
        {
            var head = items.Take(7).ToList();
            head.Add(("其他", items.Skip(7).Sum(i => i.Value)));
            items = head;
        }

        var total = items.Sum(i => i.Value);
        var position = NormalizeLegendPosition(card.LegendPosition, width >= 340 ? "right" : "bottom");
        var offsets = LegendOffsetParser.Resolve(card.LegendOffsetSpec, card.LegendOffset);
        var legendEntries = new List<SeriesLegendEntry>();
        double legendWidth = 0;
        double legendHeight = 0;
        if (card.ShowLegend && items.Count > 0)
        {
            if (position is "left" or "right")
            {
                var availableHeight = Math.Max(20, height - offsets.Top - offsets.Bottom);
                var rowHeight = Math.Min(20, Math.Max(14, availableHeight / Math.Max(items.Count, 1)));
                var maxItemWidth = 70d;
                for (var i = 0; i < items.Count; i++)
                {
                    var label = Trim(items[i].Label, 10) + " " + Pct(items[i].Value, total);
                    maxItemWidth = Math.Max(maxItemWidth, 16 + label.Length * 6.5);
                }
                legendWidth = Math.Min(maxItemWidth, Math.Max(60, width * 0.42));
                var x = position == "left" ? offsets.Left : Math.Max(offsets.Left, width - offsets.Right - legendWidth);
                for (var i = 0; i < items.Count; i++)
                {
                    var label = Trim(items[i].Label, 10) + " " + Pct(items[i].Value, total);
                    legendEntries.Add(new SeriesLegendEntry(x, offsets.Top + i * rowHeight, Palette[i % Palette.Length], label));
                }
                legendHeight = items.Count * rowHeight;
            }
            else
            {
                const double rowHeight = 16;
                var maxLineWidth = Math.Max(40, width - offsets.Left - offsets.Right);
                var cursorX = offsets.Left;
                var row = 0;
                var placed = new List<(double X, int Row, string Color, string Label)>();
                for (var i = 0; i < items.Count; i++)
                {
                    var label = Trim(items[i].Label, 8) + " " + Pct(items[i].Value, total);
                    var itemWidth = 16 + label.Length * 6.5;
                    if (cursorX > offsets.Left && cursorX + itemWidth > offsets.Left + maxLineWidth)
                    {
                        row++;
                        cursorX = offsets.Left;
                    }
                    placed.Add((cursorX, row, Palette[i % Palette.Length], label));
                    cursorX += itemWidth + 8;
                }
                legendHeight = (row + 1) * rowHeight;
                var baseY = position == "bottom" ? height - offsets.Bottom - legendHeight : offsets.Top;
                foreach (var item in placed)
                    legendEntries.Add(new SeriesLegendEntry(item.X, baseY + item.Row * rowHeight, item.Color, item.Label));
            }
        }
        var chartLeft = position == "left" && legendEntries.Count > 0 ? offsets.Left + legendWidth + 8 : 6;
        var chartRight = position == "right" && legendEntries.Count > 0 ? offsets.Right + legendWidth + 8 : 6;
        var chartTop = position == "top" && legendEntries.Count > 0 ? offsets.Top + legendHeight + 8 : 6;
        var chartBottom = position == "bottom" && legendEntries.Count > 0 ? offsets.Bottom + legendHeight + 8 : 6;
        var chartWidth = Math.Max(1, width - chartLeft - chartRight);
        var chartHeight = Math.Max(1, height - chartTop - chartBottom);
        var cx = chartLeft + chartWidth / 2;
        var cy = chartTop + chartHeight / 2;
        var radius = Math.Max(10, Math.Min(chartWidth, chartHeight) / 2 - 6);
        var inner = radius * innerRatio;

        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" xmlns=\"http://www.w3.org/2000/svg\">");

        var angle = -Math.PI / 2;
        for (var i = 0; i < items.Count; i++)
        {
            var slice = items[i].Value / total * Math.PI * 2;
            var outerStart = Point(cx, cy, radius, angle);
            var outerEnd = Point(cx, cy, radius, angle + slice);
            var large = slice > Math.PI ? 1 : 0;
            var color = Palette[i % Palette.Length];

            var path = new StringBuilder();
            path.Append('M').Append(N(outerStart.X)).Append(',').Append(N(outerStart.Y));
            path.Append(" A").Append(N(radius)).Append(',').Append(N(radius)).Append(" 0 ").Append(large).Append(" 1 ")
                .Append(N(outerEnd.X)).Append(',').Append(N(outerEnd.Y));
            if (inner > 0)
            {
                var innerEnd = Point(cx, cy, inner, angle + slice);
                var innerStart = Point(cx, cy, inner, angle);
                path.Append(" L").Append(N(innerEnd.X)).Append(',').Append(N(innerEnd.Y));
                path.Append(" A").Append(N(inner)).Append(',').Append(N(inner)).Append(" 0 ").Append(large).Append(" 0 ")
                    .Append(N(innerStart.X)).Append(',').Append(N(innerStart.Y));
            }
            else
            {
                path.Append(" L").Append(N(cx)).Append(',').Append(N(cy));
            }
            path.Append('Z');

            sb.Append("<path d=\"").Append(path).Append("\" fill=\"").Append(color)
                .Append("\" stroke=\"#fff\" stroke-width=\"1\"><title>")
                .Append(E(items[i].Label)).Append(": ").Append(E(FormatValue(items[i].Value)))
                .Append(" (").Append(Pct(items[i].Value, total)).Append(")</title></path>");
            angle += slice;
        }

        foreach (var entry in legendEntries)
        {
            sb.Append("<rect x=\"").Append(N(entry.X)).Append("\" y=\"").Append(N(entry.Y))
                .Append("\" width=\"9\" height=\"9\" rx=\"2\" fill=\"").Append(entry.Color).Append("\"></rect>");
            sb.Append("<text x=\"").Append(N(entry.X + 13)).Append("\" y=\"").Append(N(entry.Y + 9))
                .Append("\" class=\"chart-legend\">").Append(E(entry.Label)).Append("</text>");
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    private static void AppendGrid(StringBuilder sb, double left, double top, double plotW, double plotH,
        double max, double min = 0)
    {
        for (var i = 0; i <= 4; i++)
        {
            var y = top + plotH * i / 4;
            var value = min + (max - min) * (4 - i) / 4;
            sb.Append("<line x1=\"").Append(N(left)).Append("\" y1=\"").Append(N(y))
                .Append("\" x2=\"").Append(N(left + plotW)).Append("\" y2=\"").Append(N(y))
                .Append("\" stroke=\"#e5e7eb\" stroke-width=\"1\"></line>");
            sb.Append("<text x=\"").Append(N(left - 6)).Append("\" y=\"").Append(N(y + 4))
                .Append("\" class=\"chart-axis\" text-anchor=\"end\">")
                .Append(E(FormatValue(value)))
                .Append("</text>");
        }
    }

    private static void AppendXLabels(StringBuilder sb, List<string> categories, double left, double y,
        double plotW, int count, int skip)
    {
        if (count == 0) return;
        // 0 means show every category (the default); otherwise skip `skip` labels after each shown one.
        var step = Math.Max(1, skip + 1);
        for (var i = 0; i < count; i += step)
        {
            var x = left + (count == 1 ? plotW / 2 : plotW * i / (count - 1));
            sb.Append("<text x=\"").Append(N(x)).Append("\" y=\"").Append(N(y))
                .Append("\" class=\"chart-axis\" text-anchor=\"middle\">")
                .Append(E(Trim(categories.ElementAtOrDefault(i) ?? "", 8)))
                .Append("</text>");
        }
    }

    private static (double Left, double Top, double Width, double Height) PlotArea(double width, double height)
    {
        const double left = 48;
        const double right = 12;
        const double top = 10;
        const double bottom = 30;
        return (left, top, width - left - right, height - top - bottom);
    }

    private static string ChartColor(DashboardCard card) =>
        string.IsNullOrWhiteSpace(card.ChartColor) ? Palette[0] : Color(card.ChartColor, Palette[0]);

    private static (double X, double Y) Point(double cx, double cy, double radius, double angle) =>
        (cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle));

    private static string Pct(double value, double total) =>
        total <= 0 ? "0%" : (value / total * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";

    private static string FormatValue(double value)
    {
        var abs = Math.Abs(value);
        if (abs >= 100_000_000) return (value / 100_000_000).ToString("0.##", CultureInfo.InvariantCulture) + "亿";
        if (abs >= 10_000) return (value / 10_000).ToString("0.##", CultureInfo.InvariantCulture) + "万";
        return ValueFormatter.Format(value, "#,##0.##");
    }

    // ---------------------------------------------------------------- extra chart types

    /// <summary>
    /// Waterfall: every value is a delta on the running total. Increases use the card colour,
    /// decreases red, and thin connectors show how one column leads into the next.
    /// </summary>
    private static string WaterfallSvg(DashboardCard card, DashboardMetricData data, double width, double height)
    {
        var (left, top, plotW, plotH) = PlotArea(width, height);
        if (plotW <= 10 || plotH <= 10) return "";

        var values = data.Values;
        var cumulative = new List<double> { 0 };
        foreach (var value in values) cumulative.Add(cumulative[^1] + value);

        var max = Math.Max(cumulative.Max(), 0);
        var min = Math.Min(cumulative.Min(), 0);
        var span = max - min;
        if (span <= 0) span = 1;

        double Y(double value) => top + plotH - (value - min) / span * plotH;

        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");

        AppendGrid(sb, left, top, plotW, plotH, max, min);

        var n = values.Count;
        var slot = plotW / n;
        var barWidth = Math.Max(2, slot * 0.58);
        var up = ChartColor(card);
        var down = Palette.Length > 3 ? Palette[3] : "#ef4444";

        for (var i = 0; i < n; i++)
        {
            var from = cumulative[i];
            var to = cumulative[i + 1];
            var x = left + slot * i + (slot - barWidth) / 2;
            var yTop = Y(Math.Max(from, to));
            var barHeight = Math.Max(1, Math.Abs(Y(from) - Y(to)));

            sb.Append("<rect x=\"").Append(N(x)).Append("\" y=\"").Append(N(yTop))
                .Append("\" width=\"").Append(N(barWidth)).Append("\" height=\"").Append(N(barHeight))
                .Append("\" rx=\"2\" fill=\"").Append(values[i] >= 0 ? up : down).Append("\"><title>")
                .Append(E(data.Categories.ElementAtOrDefault(i))).Append(": ")
                .Append(values[i] >= 0 ? "+" : "").Append(E(data.ValueLabels.ElementAtOrDefault(i)))
                .Append(" → ").Append(E(FormatValue(to))).Append("</title></rect>");

            if (i > 0)
            {
                var linkY = Y(cumulative[i]);
                sb.Append("<line x1=\"").Append(N(x - (slot - barWidth) / 2)).Append("\" y1=\"").Append(N(linkY))
                    .Append("\" x2=\"").Append(N(x)).Append("\" y2=\"").Append(N(linkY))
                    .Append("\" stroke=\"#cbd5e1\" stroke-dasharray=\"3 3\" stroke-width=\"1\"/>");
            }
        }

        AppendXLabels(sb, data.Categories, left, top + plotH + 18, plotW, n, card.XAxisSkip);
        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>Funnel: widths follow the value, top to bottom in the given order.</summary>
    private static string FunnelSvg(DashboardCard card, DashboardMetricData data, double width, double height)
    {
        var (left, top, plotW, plotH) = PlotArea(width, height);
        if (plotW <= 10 || plotH <= 10) return "";

        var values = data.Values;
        var max = Math.Max(values.Max(), 1);
        var total = values.Sum();
        var n = values.Count;
        var rowHeight = plotH / n;

        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");

        var centerX = left + plotW / 2;
        for (var i = 0; i < n; i++)
        {
            var topWidth = Math.Max(6, values[i] / max * plotW);
            var next = i + 1 < n ? values[i + 1] : values[i] * 0.92;
            var bottomWidth = Math.Max(6, next / max * plotW);
            var y1 = top + rowHeight * i;
            var y2 = y1 + rowHeight - 2;

            sb.Append("<polygon points=\"")
                .Append(N(centerX - topWidth / 2)).Append(',').Append(N(y1)).Append(' ')
                .Append(N(centerX + topWidth / 2)).Append(',').Append(N(y1)).Append(' ')
                .Append(N(centerX + bottomWidth / 2)).Append(',').Append(N(y2)).Append(' ')
                .Append(N(centerX - bottomWidth / 2)).Append(',').Append(N(y2))
                .Append("\" fill=\"").Append(Palette[i % Palette.Length]).Append("\"><title>")
                .Append(E(data.Categories.ElementAtOrDefault(i))).Append(": ")
                .Append(E(data.ValueLabels.ElementAtOrDefault(i))).Append(" · ")
                .Append(Pct(values[i], total)).Append("</title></polygon>");

            if (rowHeight >= 18)
            {
                sb.Append("<text x=\"").Append(N(centerX)).Append("\" y=\"").Append(N(y1 + rowHeight / 2 + 4))
                    .Append("\" class=\"chart-value\" text-anchor=\"middle\" fill=\"#ffffff\">")
                    .Append(E(Trim(data.Categories.ElementAtOrDefault(i) ?? "", 10))).Append(" ")
                    .Append(E(Trim(data.ValueLabels.ElementAtOrDefault(i) ?? "", 10)))
                    .Append("</text>");
            }
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>
    /// Gauge: a semi-circular dial for the first value of the series. The dial max is the largest
    /// value rounded up to a readable step (at least 100), so a 0–86 metric fills most of the arc.
    /// </summary>
    private static string GaugeSvg(DashboardCard card, DashboardMetricData data, double width, double height)
    {
        var value = data.Values.Count > 0 ? data.Values[0] : 0;
        var max = Math.Max(Math.Max(data.Values.Max(), value), 1);
        max = NiceCeil(max);
        var ratio = Math.Clamp(value / max, 0, 1);

        var cx = width / 2;
        var cy = height * 0.68;
        var radius = Math.Min(width * 0.38, cy * 0.92);
        if (radius < 20) return "";

        static (double X, double Y) OnArc(double cx, double cy, double r, double degrees)
        {
            var angle = Math.PI * (180 - degrees) / 180;
            return (cx + r * Math.Cos(angle), cy - r * Math.Sin(angle));
        }

        string Arc(double fromDeg, double toDeg, double r, string stroke, double strokeWidth)
        {
            var start = OnArc(cx, cy, r, fromDeg);
            var end = OnArc(cx, cy, r, toDeg);
            var large = Math.Abs(toDeg - fromDeg) > 180 ? 1 : 0;
            return "<path d=\"M " + N(start.X) + " " + N(start.Y) + " A " + N(r) + " " + N(r) + " 0 " + large +
                   " 1 " + N(end.X) + " " + N(end.Y) + "\" fill=\"none\" stroke=\"" + stroke +
                   "\" stroke-width=\"" + N(strokeWidth) + "\" stroke-linecap=\"round\"/>";
        }

        var color = ChartColor(card);
        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");

        sb.Append(Arc(0, 180, radius, "#e2e8f0", 14));
        if (ratio > 0) sb.Append(Arc(0, 180 * ratio, radius, color, 14));

        var needle = OnArc(cx, cy, radius * 0.86, 180 * ratio);
        sb.Append("<line x1=\"").Append(N(cx)).Append("\" y1=\"").Append(N(cy))
            .Append("\" x2=\"").Append(N(needle.X)).Append("\" y2=\"").Append(N(needle.Y))
            .Append("\" stroke=\"").Append(color).Append("\" stroke-width=\"3\" stroke-linecap=\"round\"/>");
        sb.Append("<circle cx=\"").Append(N(cx)).Append("\" cy=\"").Append(N(cy))
            .Append("\" r=\"5\" fill=\"").Append(color).Append("\"/>");

        sb.Append("<text x=\"").Append(N(cx)).Append("\" y=\"").Append(N(cy - radius * 0.28))
            .Append("\" class=\"chart-gauge-value\" text-anchor=\"middle\" fill=\"").Append(color).Append("\">")
            .Append(E(Trim(data.ValueLabels.ElementAtOrDefault(0) ?? FormatValue(value), 12)))
            .Append("</text>");
        sb.Append("<text x=\"").Append(N(cx - radius)).Append("\" y=\"").Append(N(cy + 18))
            .Append("\" class=\"chart-axis\" text-anchor=\"middle\">0</text>");
        sb.Append("<text x=\"").Append(N(cx + radius)).Append("\" y=\"").Append(N(cy + 18))
            .Append("\" class=\"chart-axis\" text-anchor=\"middle\">").Append(E(FormatValue(max))).Append("</text>");
        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>Treemap: rectangles proportional to the value, laid out by recursive bisection.</summary>
    private static string TreemapSvg(DashboardCard card, DashboardMetricData data, double width, double height)
    {
        var (left, top, plotW, plotH) = PlotArea(width, height);
        if (plotW <= 10 || plotH <= 10) return "";

        var items = data.Values
            .Select((value, index) => (Value: Math.Max(value, 0), Index: index))
            .OrderByDescending(item => item.Value)
            .ToList();
        var total = items.Sum(item => item.Value);
        if (total <= 0) return "";

        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");

        var cells = new List<(double X, double Y, double W, double H, int Index)>();
        void Split(List<(double Value, int Index)> slice, double x, double y, double w, double h, bool vertical,
            int depth)
        {
            if (slice.Count == 0) return;
            if (slice.Count == 1)
            {
                cells.Add((x, y, w, h, slice[0].Index));
                return;
            }

            var sum = slice.Sum(item => item.Value);
            var half = sum / 2;
            var cut = 0;
            var running = 0d;
            for (var i = 0; i < slice.Count - 1; i++)
            {
                running += slice[i].Value;
                cut = i + 1;
                if (running >= half) break;
            }

            var first = slice.Take(cut).ToList();
            var second = slice.Skip(cut).ToList();
            var firstShare = sum <= 0 ? 0.5 : first.Sum(item => item.Value) / sum;

            if (vertical)
            {
                var firstHeight = h * firstShare;
                Split(first, x, y, w, firstHeight, depth % 2 == 0, depth + 1);
                Split(second, x, y + firstHeight, w, h - firstHeight, depth % 2 == 0, depth + 1);
            }
            else
            {
                var firstWidth = w * firstShare;
                Split(first, x, y, firstWidth, h, depth % 2 == 0, depth + 1);
                Split(second, x + firstWidth, y, w - firstWidth, h, depth % 2 == 0, depth + 1);
            }
        }

        Split(items, left, top, plotW, plotH, vertical: true, depth: 0);

        foreach (var cell in cells)
        {
            var color = Palette[cell.Index % Palette.Length];
            sb.Append("<rect x=\"").Append(N(cell.X + 1)).Append("\" y=\"").Append(N(cell.Y + 1))
                .Append("\" width=\"").Append(N(Math.Max(cell.W - 2, 1)))
                .Append("\" height=\"").Append(N(Math.Max(cell.H - 2, 1)))
                .Append("\" rx=\"2\" fill=\"").Append(color).Append("\"><title>")
                .Append(E(data.Categories.ElementAtOrDefault(cell.Index))).Append(": ")
                .Append(E(data.ValueLabels.ElementAtOrDefault(cell.Index))).Append("</title></rect>");

            if (cell.W > 46 && cell.H > 24)
            {
                sb.Append("<text x=\"").Append(N(cell.X + 5)).Append("\" y=\"").Append(N(cell.Y + 15))
                    .Append("\" class=\"chart-value\" fill=\"#ffffff\">")
                    .Append(E(Trim(data.Categories.ElementAtOrDefault(cell.Index) ?? "", 8)))
                    .Append("</text>");
                if (cell.H > 38)
                    sb.Append("<text x=\"").Append(N(cell.X + 5)).Append("\" y=\"").Append(N(cell.Y + 29))
                        .Append("\" class=\"chart-axis\" fill=\"#ffffff\" opacity=\"0.85\">")
                        .Append(E(Trim(data.ValueLabels.ElementAtOrDefault(cell.Index) ?? "", 8)))
                        .Append("</text>");
            }
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>
    /// Heatmap: a grid of X × Y cells coloured by the value (darker = larger). Gap cells keep the
    /// lightest shade so a missing combination is visible instead of looking like zero.
    /// </summary>
    private static string HeatmapSvg(DashboardCard card, DashboardMetricData data, double width, double height)
    {
        var xLabels = data.Categories;
        var yLabels = data.RowCategories;
        if (xLabels.Count == 0 || yLabels.Count == 0 || data.HeatCells.Count == 0) return "";

        const double left = 74;
        const double right = 12;
        const double top = 8;
        const double bottom = 34;
        var plotW = width - left - right;
        var plotH = height - top - bottom;
        if (plotW <= 20 || plotH <= 20) return "";

        var max = Math.Max(data.HeatCells.Max(cell => cell.Value), 1);
        var cellW = plotW / xLabels.Count;
        var cellH = plotH / yLabels.Count;
        var color = ChartColor(card);

        var sb = new StringBuilder();
        sb.Append("<svg class=\"chart\" viewBox=\"0 0 ").Append(N(width)).Append(' ').Append(N(height))
            .Append("\" preserveAspectRatio=\"none\" xmlns=\"http://www.w3.org/2000/svg\">");

        foreach (var cell in data.HeatCells)
        {
            var ratio = Math.Clamp(cell.Value / max, 0, 1);
            var opacity = 0.08 + 0.87 * ratio;
            var x = left + cellW * cell.X;
            var y = top + cellH * cell.Y;

            sb.Append("<rect x=\"").Append(N(x + 1)).Append("\" y=\"").Append(N(y + 1))
                .Append("\" width=\"").Append(N(Math.Max(cellW - 2, 1)))
                .Append("\" height=\"").Append(N(Math.Max(cellH - 2, 1)))
                .Append("\" rx=\"2\" fill=\"").Append(color).Append("\" fill-opacity=\"")
                .Append(N(opacity)).Append("\"><title>")
                .Append(E(xLabels.ElementAtOrDefault(cell.X))).Append(" · ")
                .Append(E(yLabels.ElementAtOrDefault(cell.Y))).Append(": ")
                .Append(E(cell.Label)).Append("</title></rect>");

            if (cellW >= 44 && cellH >= 22)
                sb.Append("<text x=\"").Append(N(x + cellW / 2)).Append("\" y=\"").Append(N(y + cellH / 2 + 4))
                    .Append("\" class=\"chart-value\" text-anchor=\"middle\" fill=\"")
                    .Append(ratio > 0.55 ? "#ffffff" : "#334155").Append("\">")
                    .Append(E(Trim(cell.Label, 9))).Append("</text>");
        }

        var xLabelStep = Math.Max(1, card.XAxisSkip + 1);
        for (var x = 0; x < xLabels.Count; x += xLabelStep)
        {
            sb.Append("<text x=\"").Append(N(left + cellW * x + cellW / 2)).Append("\" y=\"")
                .Append(N(top + plotH + 16)).Append("\" class=\"chart-axis\" text-anchor=\"middle\">")
                .Append(E(Trim(xLabels[x], 8))).Append("</text>");
        }

        for (var y = 0; y < yLabels.Count; y++)
        {
            sb.Append("<text x=\"").Append(N(left - 6)).Append("\" y=\"")
                .Append(N(top + cellH * y + cellH / 2 + 4)).Append("\" class=\"chart-axis\" text-anchor=\"end\">")
                .Append(E(Trim(yLabels[y], 10))).Append("</text>");
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>Rounds a dial maximum up to 1 / 2 / 5 × 10^n so the labels stay readable.</summary>
    private static double NiceCeil(double value)
    {
        if (value <= 0) return 1;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        var normalized = value / magnitude;
        var step = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10;
        return step * magnitude;
    }

    // ---------------------------------------------------------------- helpers

    private static string DisplayName(DashboardCanvas canvas) =>
        string.IsNullOrWhiteSpace(canvas.Name) ? "未命名画布" : canvas.Name;

    private static string Px(double value) => N(value) + "px";

    private static string N(double value) =>
        Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Left offset of a visible frozen column: sum of widths of earlier visible columns.</summary>
    private static double FrozenOffset(IReadOnlyList<int> visibleColumns, DashboardTableData data, int visibleIndex)
    {
        var offset = 0d;
        for (var i = 0; i < visibleIndex; i++)
        {
            var original = visibleColumns[i];
            offset += data.Widths.ElementAtOrDefault(original) is > 0 ? data.Widths[original]!.Value : 120;
        }
        return offset;
    }

    private static string NormalizeAlign(string? value)
    {
        var align = (value ?? "").Trim().ToLowerInvariant();
        return align is "center" or "right" ? align : "left";
    }

    private static string NormalizeLegendPosition(string? value, string fallback)
    {
        var position = (value ?? "").Trim().ToLowerInvariant();
        return position is "top" or "right" or "bottom" or "left" ? position : fallback;
    }

    private static string E(string? text) => WebUtility.HtmlEncode(text ?? "");

    private static string Trim(string? text, int max)
    {
        var value = text ?? "";
        return value.Length <= max ? value : value[..Math.Max(1, max - 1)] + "…";
    }

    /// <summary>Allows only simple CSS color values; everything else falls back.</summary>
    private static string CanvasBackground(DashboardDefinition dashboard)
    {
        var mode = (dashboard.BackgroundMode ?? "").Trim().ToLowerInvariant();
        return mode switch
        {
            "theme" => "#eef2f6",
            "primary" => "rgba(0,150,136,.06)",
            _ => Color(dashboard.Background, "#eef2f6")
        };
    }

    private static string CardBackground(DashboardCard card)
    {
        var mode = (card.BackgroundMode ?? "").Trim().ToLowerInvariant();
        return mode switch
        {
            "theme" => "#ffffff",
            "primary" => "rgba(0,150,136,.10)",
            _ => Color(card.Background, "#ffffff")
        };
    }

    private static string? CardFontFamily(DashboardCard card)
    {
        return (card.FontFamily ?? "").Trim().ToLowerInvariant() switch
        {
            "sans" => "'PingFang SC','Microsoft YaHei UI','Noto Sans CJK SC','Segoe UI',sans-serif",
            "serif" => "'Songti SC',SimSun,'Noto Serif CJK SC','Source Han Serif SC',serif",
            "kai" => "KaiTi,STKaiti,'Kaiti SC','AR PL UKai CN',serif",
            "mono" => "'JetBrains Mono',Consolas,'Courier New',monospace",
            _ => null
        };
    }

    private static string CardTextColor(DashboardCard card, string legacyFallback, string themeColor)
    {
        var mode = (card.TextColorMode ?? "").Trim().ToLowerInvariant();
        return mode switch
        {
            "theme" => themeColor,
            "primary" => "#00796b",
            "custom" => Color(card.Color, legacyFallback),
            _ => Color(card.Color, legacyFallback)
        };
    }

    private static string Color(string? value, string fallback)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0 || text.Length > 40) return fallback;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch) || ch is '#' or '(' or ')' or ',' or '.' or '%' or ' ' or '-' or '+')
                continue;
            return fallback;
        }
        return text;
    }

    private const string Css = """
        * { box-sizing: border-box; }
        body {
            margin: 0;
            padding: 0;
            background: #eef1f5;
            color: #0f172a;
            -webkit-print-color-adjust: exact;
            print-color-adjust: exact;
            font-family: "Microsoft YaHei UI", "PingFang SC", "Noto Sans CJK SC", "Segoe UI", sans-serif;
        }
        .stage { padding: 24px; }
        .canvas {
            position: relative;
            flex: 0 0 auto;
            overflow: hidden;
            display: none;
            margin: 0 auto;
            border-radius: 12px;
            box-shadow: 0 10px 30px rgba(15, 23, 42, .10);
        }
        .canvas.active { display: block; }
        .dash-nav {
            position: fixed;
            top: 12px;
            left: 50%;
            transform: translateX(-50%);
            z-index: 999;
            display: flex;
            gap: 6px;
            padding: 6px;
            border-radius: 999px;
            background: rgba(255, 255, 255, .92);
            box-shadow: 0 4px 18px rgba(15, 23, 42, .12);
            backdrop-filter: blur(8px);
        }
        .dash-nav button {
            border: 0;
            padding: 6px 14px;
            border-radius: 999px;
            background: transparent;
            color: #475569;
            font-size: 13px;
            cursor: pointer;
            font-family: inherit;
        }
        .dash-nav button.active { background: #0d9488; color: #fff; }
        .card {
            position: absolute;
            overflow: hidden;
            transition: transform .12s ease, box-shadow .12s ease;
        }
        .card.linked:hover { transform: translateY(-2px); box-shadow: 0 10px 26px rgba(15, 23, 42, .16); }
        .card-inner {
            position: absolute;
            inset: 0;
            padding: 16px;
            display: flex;
            flex-direction: column;
            gap: 8px;
            overflow: hidden;
        }
        .card-title {
            font-size: 13px;
            font-weight: 600;
            color: #64748b;
            letter-spacing: .02em;
            flex: 0 0 auto;
            white-space: nowrap;
            overflow: hidden;
            text-overflow: ellipsis;
        }
        .card-body { position: relative; flex: 1 1 auto; min-height: 0; }
        .card-error {
            height: 100%;
            display: flex;
            align-items: center;
            justify-content: center;
            padding: 8px;
            text-align: center;
            font-size: 12px;
            color: #b91c1c;
            background: #fef2f2;
            border-radius: 8px;
            white-space: pre-wrap;
        }
        .card-empty {
            height: 100%;
            display: flex;
            align-items: center;
            justify-content: center;
            color: #94a3b8;
            font-size: 13px;
        }
        .metric {
            height: 100%;
            display: flex;
            flex-direction: column;
            justify-content: center;
            gap: 6px;
        }
        .metric-value {
            font-weight: 700;
            line-height: 1.12;
            letter-spacing: -.02em;
            word-break: break-all;
        }
        .metric-unit { font-size: 13px; color: #94a3b8; }
        .text-card {
            height: 100%;
            overflow: hidden;
            line-height: 1.55;
            white-space: pre-wrap;
            word-break: break-word;
        }
        .card-image {
            width: 100%;
            height: 100%;
            display: block;
            border-radius: 6px;
        }
        .image-empty {
            height: 100%;
            display: flex;
            align-items: center;
            justify-content: center;
            border: 1px dashed #cbd5e1;
            border-radius: 6px;
            color: #94a3b8;
            font-size: 13px;
        }
        .table-wrap { height: 100%; overflow: auto; }
        .table-wrap table { width: 100%; border-collapse: collapse; font-variant-numeric: tabular-nums; }
        .table-wrap th {
            position: sticky;
            top: 0;
            background: #f8fafc;
            color: #475569;
            font-weight: 600;
            text-align: left;
        }
        .table-wrap th, .table-wrap td {
            padding: 5px 8px;
            border-bottom: 1px solid #eef2f7;
            white-space: nowrap;
        }
        .table-wrap tbody tr:nth-child(even) { background: #fbfcfe; }
        .table-wrap tbody tr.summary-row { background: #f1f5f9; }
        .layout-table-wrap { height: 100%; overflow: auto; }
        .layout-table { width: 100%; border-collapse: collapse; font-variant-numeric: tabular-nums; }
        .layout-table td { padding: 5px 8px; border-bottom: 1px solid #e5e7eb; white-space: nowrap; }
        .layout-table .layout-row-header td { background: #f8fafc; font-weight: 600; }
        .layout-table .layout-row-subtotal td, .layout-table .layout-row-summary td { background: #f1f5f9; font-weight: 600; }
        .table-note { flex: 0 0 auto; font-size: 11px; color: #94a3b8; padding-top: 4px; }
        .chart { width: 100%; height: 100%; display: block; overflow: visible; }
        .chart-axis, .chart-legend {
            font-size: 10px;
            fill: #94a3b8;
            font-family: inherit;
        }
        .chart-value { font-size: 10px; fill: #475569; font-family: inherit; }
        .chart-gauge-value { font-size: 22px; font-weight: 600; font-family: inherit; }
        @media print {
            body { background: #fff; }
            .stage { padding: 0; display: block; }
            .dash-nav { display: none; }
            .canvas { display: block !important; box-shadow: none; border-radius: 0; page-break-after: always; }
        }
        """;

    private const string NavScript = """
        <script>
        function showCanvas(id) {
          document.querySelectorAll('.canvas').forEach(function (el) {
            el.classList.toggle('active', el.getAttribute('data-canvas') === id);
          });
          document.querySelectorAll('.dash-nav button').forEach(function (btn) {
            btn.classList.toggle('active', btn.getAttribute('data-target') === id);
          });
          window.scrollTo({ top: 0, behavior: 'smooth' });
        }
        document.querySelectorAll('.dash-nav button').forEach(function (btn) {
          btn.addEventListener('click', function () { showCanvas(btn.getAttribute('data-target')); });
        });
        </script>
        """;
}
