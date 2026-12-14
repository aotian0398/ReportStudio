using ReportStudio.Dashboards;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Tables;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>The four extra chart types render on the export path (dashboard HTML / PDF).</summary>
public class DashboardChartTests
{
    private static string Render(string chartType, params double[] values)
    {
        var dashboard = new DashboardDefinition { Id = "dash_chart", Width = 800, Height = 400 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_chart",
            Name = "页",
            IsStart = true,
            Cards =
            {
                new DashboardCard
                {
                    Id = "card_chart", Type = "chart", ChartType = chartType,
                    W = 480, H = 280, ShowValues = true
                }
            }
        };
        dashboard.Canvases.Add(canvas);

        var data = new Dictionary<string, DashboardCardData>
        {
            ["card_chart"] = new()
            {
                Metric = new DashboardMetricData
                {
                    IsSeries = true,
                    Categories = values.Select((_, i) => $"类{i + 1}").ToList(),
                    Values = values.ToList(),
                    ValueLabels = values.Select(v => v.ToString("0.##")).ToList()
                }
            }
        };

        return DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, card) => data.TryGetValue(card.Id, out var value) ? value : null,
            new Dictionary<string, string>(), navigation: false);
    }

    [Fact]
    public void Waterfall_draws_running_total_bars_and_connectors()
    {
        var html = Render("waterfall", 10, -4, 6);

        Assert.Contains("<svg", html);
        Assert.Contains("stroke-dasharray=\"3 3\"", html);          // connector
        Assert.Contains("fill=\"#ef4444\"", html);                 // the negative step
        Assert.Contains("类3", html);
    }

    [Fact]
    public void Funnel_draws_one_polygon_per_step()
    {
        var html = Render("funnel", 100, 60, 25);

        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "<polygon").Count);
        Assert.Contains("54.1%", html);                            // 100 of 185
        Assert.Contains("类1", html);
    }

    [Fact]
    public void Gauge_draws_an_arc_a_needle_and_the_value()
    {
        var html = Render("gauge", 86);

        Assert.Contains("chart-gauge-value", html);
        Assert.Contains("86", html);
        Assert.Contains("<circle", html);                          // pivot
        Assert.Contains(">0<", html);                              // min label
        Assert.Contains("100", html);                              // nice max for 86
    }

    [Fact]
    public void Treemap_draws_a_rectangle_per_category()
    {
        var html = Render("treemap", 50, 30, 20);

        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "<rect").Count);
        Assert.Contains("类1", html);
    }

    [Fact]
    public void Heatmap_builds_the_full_grid_from_three_columns()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_heat",
            Name = "热力数据",
            SourceId = TestEnv.SourceId,
            Columns =
            {
                new TableColumn { Name = "类别", Kind = "field", Field = "类别" },
                new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
                new TableColumn { Name = "数量", Kind = "field", Field = "数量" }
            }
        });

        var dashboard = new DashboardDefinition { Id = "dash_heat", Width = 800, Height = 400 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_heat",
            Name = "页",
            IsStart = true,
            Cards =
            {
                new DashboardCard
                {
                    Id = "card_heat", Type = "chart", ChartType = "heatmap", TableId = "tbl_heat",
                    CategoryColumn = "类别", SeriesColumn = "名称", ValueColumn = "数量"
                }
            }
        };
        dashboard.Canvases.Add(canvas);

        var xlsx = new XlsxService(env.Files);
        var evaluator = new DashboardEvaluator(env.Store, new MetricEngine(env.Store, xlsx),
            new TableEngine(env.Store, xlsx));
        using var db = new DuckDbSession();
        var metric = evaluator.Evaluate(dashboard, canvas, db)["card_heat"].Metric!;

        Assert.Equal(new[] { "甲", "乙" }, metric.Categories);
        Assert.Equal(new[] { "A", "B", "C" }, metric.RowCategories);
        // Every combination is present, including the empty ones.
        Assert.Equal(6, metric.HeatCells.Count);

        double Value(string x, string y) => metric.HeatCells.Single(cell =>
            metric.Categories[cell.X] == x && metric.RowCategories[cell.Y] == y).Value;

        Assert.Equal(1d, Value("甲", "A"));
        Assert.Equal(2d, Value("乙", "B"));
        Assert.Equal(3d, Value("甲", "C"));
        Assert.Equal(0d, Value("乙", "A"));
    }

    [Fact]
    public void Heatmap_without_a_second_text_column_reports_a_clear_error()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_heat2",
            Name = "只有数值",
            SourceId = TestEnv.SourceId,
            Columns = { new TableColumn { Name = "数量", Kind = "field", Field = "数量" } }
        });

        var dashboard = new DashboardDefinition { Id = "dash_heat2", Width = 800, Height = 400 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_heat2",
            Name = "页",
            IsStart = true,
            Cards = { new DashboardCard { Id = "card_heat2", Type = "chart", ChartType = "heatmap", TableId = "tbl_heat2" } }
        };
        dashboard.Canvases.Add(canvas);

        var xlsx = new XlsxService(env.Files);
        var evaluator = new DashboardEvaluator(env.Store, new MetricEngine(env.Store, xlsx),
            new TableEngine(env.Store, xlsx));
        using var db = new DuckDbSession();

        var error = evaluator.Evaluate(dashboard, canvas, db)["card_heat2"].Error!;
        Assert.Contains("第二个文本列", error);
    }

    [Fact]
    public void Heatmap_svg_shades_every_cell()
    {
        var dashboard = new DashboardDefinition { Id = "dash_hm", Width = 800, Height = 400 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_hm",
            Name = "页",
            IsStart = true,
            Cards = { new DashboardCard { Id = "card_hm", Type = "chart", ChartType = "heatmap" } }
        };
        dashboard.Canvases.Add(canvas);

        var data = new Dictionary<string, DashboardCardData>
        {
            ["card_hm"] = new()
            {
                Metric = new DashboardMetricData
                {
                    IsSeries = true,
                    Categories = { "甲", "乙" },
                    RowCategories = { "A", "B" },
                    HeatCells =
                    {
                        new DashboardHeatCell { X = 0, Y = 0, Value = 10, Label = "10" },
                        new DashboardHeatCell { X = 1, Y = 0, Value = 0, Label = "0" },
                        new DashboardHeatCell { X = 0, Y = 1, Value = 5, Label = "5" },
                        new DashboardHeatCell { X = 1, Y = 1, Value = 2, Label = "2" }
                    },
                    Values = { 10, 0, 5, 2 }
                }
            }
        };

        var html = DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, card) => data.TryGetValue(card.Id, out var value) ? value : null,
            new Dictionary<string, string>(), navigation: false);

        Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(html, "fill-opacity").Count);
        Assert.Contains("fill-opacity=\"0.95\"", html);   // the max cell
        Assert.Contains("A", html);
        Assert.Contains("乙", html);
    }

    [Fact]
    public void An_empty_series_still_reports_no_data()
    {
        var html = Render("gauge");

        Assert.Contains("暂无数据", html);
    }
}
