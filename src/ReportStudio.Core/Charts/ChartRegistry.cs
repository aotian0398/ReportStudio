using ReportStudio.Models;

namespace ReportStudio.Charts;

/// <summary>Feature flags for one chart type; the designer and renderers use this to decide which controls apply.</summary>
public sealed class ChartCapabilities
{
    /// <summary>Can plot a metric (series metric or scalar metric, depending on <see cref="ChartTypeDefinition.DataShape"/>).</summary>
    public bool SeriesMetric { get; init; }
    /// <summary>Can plot category / value columns read from a table.</summary>
    public bool TableColumns { get; init; }
    /// <summary>Supports multiple metric or value-column series on one axis.</summary>
    public bool MultiSeries { get; init; }
    /// <summary>Shows a legend (and legend position / offset controls).</summary>
    public bool Legend { get; init; }
    /// <summary>Supports smoothing line / area curves.</summary>
    public bool SmoothLine { get; init; }
    /// <summary>Can display numeric values on the marks.</summary>
    public bool ShowValues { get; init; }
    /// <summary>Horizontal orientation.</summary>
    public bool Horizontal { get; init; }
    /// <summary>Supports the second dimension (<c>SeriesColumn</c>).</summary>
    public bool SeriesColumn { get; init; }
    /// <summary>Supports skipping X-axis category labels.</summary>
    public bool XAxisSkip { get; init; }
    /// <summary>Uses the chart colour / per-series colours.</summary>
    public bool Color { get; init; }
}

/// <summary>One registered chart type with its data shape, aliases and capability declaration.</summary>
public sealed class ChartTypeDefinition
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Category { get; init; } = "";
    public string Description { get; init; } = "";
    /// <summary>series (metric series / table columns) | points (table x/y) | matrix (table x/y/value) | scalar (single value).</summary>
    public string DataShape { get; init; } = "series";
    public IReadOnlyList<string> Aliases { get; init; } = Array.Empty<string>();
    public ChartCapabilities Capabilities { get; init; } = new();
}

/// <summary>
/// Single source of truth for dashboard chart types. The evaluator, HTML renderer, API validation and
/// the designer (through <c>GET /api/charts</c> / <c>/api/state</c>) all read this registry, so a new
/// chart type is added here plus its renderer branch.
/// </summary>
public static class ChartRegistry
{
    public const string DefaultChartType = "bar";
    public const int ConfigVersion = 1;

    private static readonly ChartCapabilities BarCapabilities = new()
    {
        SeriesMetric = true,
        TableColumns = true,
        MultiSeries = true,
        Legend = true,
        ShowValues = true,
        XAxisSkip = true,
        Color = true
    };

    public static IReadOnlyList<ChartTypeDefinition> All { get; } = new List<ChartTypeDefinition>
    {
        new()
        {
            Id = "bar",
            Name = "柱状图",
            Category = "comparison",
            Description = "按分类比较数值，支持多系列与表格列。",
            DataShape = "series",
            Aliases = new[] { "column" },
            Capabilities = BarCapabilities
        },
        new()
        {
            Id = "barh",
            Name = "横向柱状图",
            Category = "comparison",
            Description = "横向条形，适合分类名称较长的排行。",
            DataShape = "series",
            Aliases = new[] { "horizontal-bar", "horizontalbar", "hbar" },
            Capabilities = new ChartCapabilities
            {
                SeriesMetric = true,
                TableColumns = true,
                MultiSeries = true,
                Legend = true,
                ShowValues = true,
                XAxisSkip = true,
                Color = true,
                Horizontal = true
            }
        },
        new()
        {
            Id = "line",
            Name = "折线图",
            Category = "trend",
            Description = "展示随时间或有序分类的变化趋势，支持平滑曲线。",
            DataShape = "series",
            Aliases = new[] { "line-chart", "linechart" },
            Capabilities = new ChartCapabilities
            {
                SeriesMetric = true,
                TableColumns = true,
                MultiSeries = true,
                Legend = true,
                SmoothLine = true,
                ShowValues = true,
                XAxisSkip = true,
                Color = true
            }
        },
        new()
        {
            Id = "area",
            Name = "面积图",
            Category = "trend",
            Description = "折线下方填充颜色的趋势图，支持平滑曲线。",
            DataShape = "series",
            Aliases = new[] { "area-chart", "areachart" },
            Capabilities = new ChartCapabilities
            {
                SeriesMetric = true,
                TableColumns = true,
                MultiSeries = true,
                Legend = true,
                SmoothLine = true,
                ShowValues = true,
                XAxisSkip = true,
                Color = true
            }
        },
        new()
        {
            Id = "pie",
            Name = "饼图",
            Category = "composition",
            Description = "展示各部分占整体的比例。",
            DataShape = "series",
            Aliases = new[] { "pie-chart", "piechart" },
            Capabilities = new ChartCapabilities
            {
                SeriesMetric = true,
                TableColumns = true,
                Legend = true,
                ShowValues = true,
                Color = true
            }
        },
        new()
        {
            Id = "donut",
            Name = "环形图",
            Category = "composition",
            Description = "中心留空的饼图。",
            DataShape = "series",
            Aliases = new[] { "doughnut", "donut-chart", "donutchart" },
            Capabilities = new ChartCapabilities
            {
                SeriesMetric = true,
                TableColumns = true,
                Legend = true,
                ShowValues = true,
                Color = true
            }
        },
        new()
        {
            Id = "scatter",
            Name = "散点图",
            Category = "correlation",
            Description = "从表格读取 X / Y 两列，展示两个数值之间的关系。",
            DataShape = "points",
            Aliases = new[] { "scatter-plot", "scatterplot", "scatter-chart" },
            Capabilities = new ChartCapabilities
            {
                TableColumns = true,
                Color = true
            }
        },
        new()
        {
            Id = "bubble",
            Name = "气泡图",
            Category = "correlation",
            Description = "在散点图基础上增加气泡大小列。",
            DataShape = "points",
            Aliases = new[] { "bubble-chart", "bubblechart" },
            Capabilities = new ChartCapabilities
            {
                TableColumns = true,
                Color = true
            }
        },
        new()
        {
            Id = "waterfall",
            Name = "瀑布图",
            Category = "flow",
            Description = "把每个数值视为对累计值的增减，展示构成变化。",
            DataShape = "series",
            Aliases = new[] { "waterfall-chart", "waterfallchart" },
            Capabilities = new ChartCapabilities
            {
                SeriesMetric = true,
                TableColumns = true,
                ShowValues = true,
                Color = true
            }
        },
        new()
        {
            Id = "funnel",
            Name = "漏斗图",
            Category = "flow",
            Description = "按给定顺序从上到下展示逐级收敛的数值。",
            DataShape = "series",
            Aliases = new[] { "funnel-chart", "funnelchart" },
            Capabilities = new ChartCapabilities
            {
                SeriesMetric = true,
                TableColumns = true,
                ShowValues = true,
                Color = true
            }
        },
        new()
        {
            Id = "gauge",
            Name = "仪表盘",
            Category = "progress",
            Description = "展示单个标量度量值。",
            DataShape = "scalar",
            Aliases = new[] { "gauge-chart", "gaugechart", "dial" },
            Capabilities = new ChartCapabilities
            {
                SeriesMetric = true,
                Color = true
            }
        },
        new()
        {
            Id = "treemap",
            Name = "矩形树图",
            Category = "composition",
            Description = "用嵌套矩形面积展示层级或占比。",
            DataShape = "series",
            Aliases = new[] { "tree-map", "treemap-chart" },
            Capabilities = new ChartCapabilities
            {
                SeriesMetric = true,
                TableColumns = true,
                ShowValues = true,
                Color = true
            }
        },
        new()
        {
            Id = "heatmap",
            Name = "热力图",
            Category = "matrix",
            Description = "从表格读取 X / Y / 数值三列，以颜色深浅展示矩阵。",
            DataShape = "matrix",
            Aliases = new[] { "heat-map", "heatmap-chart" },
            Capabilities = new ChartCapabilities
            {
                TableColumns = true,
                SeriesColumn = true,
                Legend = true,
                Color = true
            }
        }
    };

    private static string Key(string? value) =>
        new string((value ?? "").Trim().ToLowerInvariant().Where(ch => ch is not ('-' or '_' or ' ')).ToArray());

    /// <summary>Finds a chart type by canonical id or a legacy alias; null when unknown.</summary>
    public static ChartTypeDefinition? Find(string? chartType)
    {
        var key = Key(chartType);
        if (key.Length == 0) return null;
        foreach (var definition in All)
        {
            if (Key(definition.Id) == key) return definition;
            if (definition.Aliases.Any(alias => Key(alias) == key)) return definition;
        }
        return null;
    }

    /// <summary>Canonical chart type id; unknown or empty values fall back to <see cref="DefaultChartType"/>.</summary>
    public static string Normalize(string? chartType) => Find(chartType)?.Id ?? DefaultChartType;

    public static ChartCapabilities CapabilitiesFor(string? chartType) =>
        Find(chartType)?.Capabilities ?? All[0].Capabilities;

    public static bool IsPointChart(string? chartType) =>
        Find(chartType)?.DataShape is "points";

    public static bool IsMatrixChart(string? chartType) =>
        Find(chartType)?.DataShape is "matrix";
}

/// <summary>
/// Compatibility layer for dashboard card configuration. Old dashboards may carry chart aliases
/// (<c>column</c>, <c>doughnut</c>, <c>horizontal-bar</c>, …) or unknown enum values; normalising
/// them to the current registry shape keeps stored definitions readable without a schema bump.
/// </summary>
public static class ChartConfigCompat
{
    public const string Version = "1";

    private static readonly string[] LegendPositions = { "auto", "top", "right", "bottom", "left" };

    /// <summary>Normalises one card in place; returns true when anything changed.</summary>
    public static bool NormalizeCard(DashboardCard? card)
    {
        if (card is null) return false;
        var changed = false;

        var type = (card.Type ?? "").Trim().ToLowerInvariant();
        if (type != card.Type)
        {
            card.Type = type.Length == 0 ? "metric" : type;
            changed = true;
        }

        var chartType = ChartRegistry.Normalize(card.ChartType);
        if (!string.Equals(card.ChartType, chartType, StringComparison.Ordinal))
        {
            card.ChartType = chartType;
            changed = true;
        }

        var legendPosition = (card.LegendPosition ?? "").Trim().ToLowerInvariant();
        if (!LegendPositions.Contains(legendPosition)) legendPosition = "auto";
        if (!string.Equals(card.LegendPosition, legendPosition, StringComparison.Ordinal))
        {
            card.LegendPosition = legendPosition;
            changed = true;
        }

        if (card.SeriesColors is null)
        {
            card.SeriesColors = new List<string>();
            changed = true;
        }
        if (card.MetricIds is null)
        {
            card.MetricIds = new List<string>();
            changed = true;
        }
        if (card.ValueColumns is null)
        {
            card.ValueColumns = new List<string>();
            changed = true;
        }

        return changed;
    }

    /// <summary>Normalises every card of every canvas; returns the number of changed cards.</summary>
    public static int NormalizeDashboard(DashboardDefinition? dashboard)
    {
        if (dashboard?.Canvases is null) return 0;
        var changed = 0;
        foreach (var canvas in dashboard.Canvases)
        {
            if (canvas?.Cards is null) continue;
            foreach (var card in canvas.Cards)
                if (NormalizeCard(card)) changed++;
        }
        return changed;
    }
}
