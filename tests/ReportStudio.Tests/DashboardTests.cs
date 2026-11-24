using ReportStudio.Dashboards;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public class DashboardTests
{
    private static DashboardDefinition SampleDashboard()
    {
        var canvas = new DashboardCanvas
        {
            Id = "canvas_main",
            Name = "总览",
            IsStart = true,
            Cards =
            {
                new DashboardCard { Id = "card_kpi", Type = "metric", MetricId = "m_count", Title = "记录数" },
                new DashboardCard { Id = "card_chart", Type = "chart", MetricId = "m_by_cat", ChartType = "bar", Title = "按类别" },
                new DashboardCard { Id = "card_table", Type = "table", TableId = "tbl_dash", Title = "明细" },
                new DashboardCard { Id = "card_text", Type = "text", Text = "<b>注意</b>" },
                new DashboardCard { Id = "card_image", Type = "image", ImageName = "a.png" }
            }
        };

        return new DashboardDefinition
        {
            Id = "dash_test",
            Name = "测试看板",
            Width = 1200,
            Height = 700,
            Canvases = { canvas }
        };
    }

    private static DashboardEvaluator Evaluator(TestEnv env)
    {
        var xlsx = new XlsxService(env.Paths);
        return new DashboardEvaluator(env.Store, new MetricEngine(env.Store, xlsx), new TableEngine(env.Store, xlsx));
    }

    [Fact]
    public void Evaluates_metric_series_and_table_cards()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_dash",
            Name = "看板表格",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            Columns = { new TableColumn { Name = "数量", Kind = "agg", Agg = "sum", Field = "数量", Format = "0.00" } }
        });
        var dashboard = SampleDashboard();
        var canvas = dashboard.Canvases[0];

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db);

        Assert.Null(data["card_kpi"].Error);
        Assert.Equal("3", data["card_kpi"].Metric!.Display);

        Assert.Null(data["card_chart"].Error);
        Assert.True(data["card_chart"].Metric!.IsSeries);
        Assert.NotEmpty(data["card_chart"].Metric!.Categories);
        Assert.Equal(data["card_chart"].Metric!.Values.Count, data["card_chart"].Metric!.ValueLabels.Count);

        Assert.Null(data["card_table"].Error);
        Assert.Equal(new[] { "类别", "数量" }, data["card_table"].Table!.Columns);
        Assert.NotEmpty(data["card_table"].Table!.Rows);
        Assert.EndsWith(".00", data["card_table"].Table!.Rows[0][1]);

        Assert.Null(data["card_text"].Metric);
        Assert.Null(data["card_image"].Table);
    }

    [Fact]
    public void Chart_card_rejects_scalar_metrics_and_metric_card_rejects_series()
    {
        using var env = new TestEnv();
        var dashboard = SampleDashboard();
        dashboard.Canvases[0].Cards[0].MetricId = "m_by_cat"; // scalar card -> series metric
        dashboard.Canvases[0].Cards[1].MetricId = "m_count";  // chart card -> scalar metric

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, dashboard.Canvases[0], db);

        Assert.Contains("序列", data["card_kpi"].Error);
        Assert.Contains("分组字段", data["card_chart"].Error);
    }

    [Fact]
    public void Card_format_overrides_the_metric_format()
    {
        using var env = new TestEnv();
        var dashboard = SampleDashboard();
        dashboard.Canvases[0].Cards[0].Format = "0.00";

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, dashboard.Canvases[0], db);

        Assert.Equal("3.00", data["card_kpi"].Metric!.Display);
    }

    // ------------------------------------------------------------ HTML export

    private static string RenderSample()
    {
        var dashboard = SampleDashboard();
        var second = new DashboardCanvas
        {
            Id = "canvas_detail",
            Name = "明细",
            Cards = { new DashboardCard { Id = "card_link", Type = "text", Text = "返回", LinkCanvasId = "canvas_main" } }
        };
        dashboard.Canvases.Add(second);
        var data = new Dictionary<string, DashboardCardData>(StringComparer.OrdinalIgnoreCase)
        {
            ["card_kpi"] = new()
            {
                CardId = "card_kpi",
                Metric = new DashboardMetricData { Display = "3", Value = 3, Unit = "台", IsSeries = false }
            },
            ["card_chart"] = new()
            {
                CardId = "card_chart",
                Metric = new DashboardMetricData
                {
                    IsSeries = true,
                    Categories = new List<string> { "甲", "乙" },
                    Values = new List<double> { 2, 1 },
                    ValueLabels = new List<string> { "2", "1" }
                }
            },
            ["card_table"] = new()
            {
                CardId = "card_table",
                Table = new DashboardTableData
                {
                    Columns = new List<string> { "类别", "数量" },
                    Rows = new List<List<string>> { new() { "甲", "2" } },
                    TotalRows = 1
                }
            }
        };
        var images = new Dictionary<string, string> { ["a.png"] = "data:image/png;base64,AAAA" };

        return DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, card) => data.TryGetValue(card.Id, out var value) ? value : null,
            images, navigation: true);
    }

    [Fact]
    public void Html_export_contains_cards_charts_and_navigation()
    {
        var html = RenderSample();

        Assert.Contains("<html", html);
        Assert.Contains("测试看板", html);
        Assert.Contains("记录数", html);
        Assert.Contains("台", html);
        Assert.Contains("<svg", html);               // chart
        Assert.Contains("<table", html);             // table
        Assert.Contains("data:image/png;base64,AAAA", html);
        Assert.Contains("showCanvas('canvas_main')", html); // card link
        Assert.Contains("dash-nav", html);           // multi-canvas navigation
        Assert.Contains("&lt;b&gt;注意&lt;/b&gt;", html); // text is escaped
    }

    [Fact]
    public void Store_round_trips_dashboards()
    {
        using var env = new TestEnv();
        env.Store.Dashboards.Add(SampleDashboard());
        env.Store.SaveAll();

        var reloaded = new ReportStore(env.Paths);
        var dashboard = Assert.Single(reloaded.Dashboards, d => d.Id == "dash_test");

        Assert.Equal("测试看板", dashboard.Name);
        Assert.Equal(1200, dashboard.Width);
        Assert.Equal(5, dashboard.Canvases[0].Cards.Count);
        Assert.Equal("m_by_cat", dashboard.Canvases[0].Cards[1].MetricId);
    }
}
