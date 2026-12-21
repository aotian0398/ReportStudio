using System.Text.RegularExpressions;
using ReportStudio.Dashboards;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public class DashboardMultiSeriesTests
{
    private static DashboardEvaluator Evaluator(TestEnv env)
    {
        var xlsx = new XlsxService(env.Files);
        return new DashboardEvaluator(env.Store, new MetricEngine(env.Store, xlsx), new TableEngine(env.Store, xlsx));
    }

    private static DashboardMetricData EvaluateCard(TestEnv env, DashboardCard card)
    {
        var canvas = new DashboardCanvas { Id = "canvas_multi", Name = "多系列", Cards = { card } };
        var dashboard = new DashboardDefinition { Id = "dash_multi", Name = "多系列", Canvases = { canvas } };
        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db);
        Assert.Null(data[card.Id].Error);
        return data[card.Id].Metric!;
    }

    private static double ValueOf(DashboardMetricData data, string seriesName, string category)
    {
        var series = data.Series.Single(item => item.Name == seriesName);
        var index = data.Categories.IndexOf(category);
        Assert.True(index >= 0, $"分类缺少 {category}");
        return series.Values[index];
    }

    [Fact]
    public void Multiple_metrics_become_named_series_aligned_by_category()
    {
        using var env = new TestEnv();
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_sum_cat", Name = "数量合计（类别）", SourceId = TestEnv.SourceId,
            Agg = "sum", Field = "数量", GroupBy = "类别", Format = "#,##0"
        });
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_only_jia", Name = "甲类数量", SourceId = TestEnv.SourceId,
            Agg = "sum", Field = "数量", GroupBy = "类别",
            Filters = { new FilterDefinition { Field = "类别", Operator = "=", Value = "甲" } }
        });

        var data = EvaluateCard(env, new DashboardCard
        {
            Id = "card_multi", Type = "chart", ChartType = "bar",
            MetricIds = { "m_by_cat", "m_sum_cat", "m_only_jia" }
        });

        Assert.True(data.IsSeries);
        Assert.Equal(new[] { "按类别计数", "数量合计（类别）", "甲类数量" },
            data.Series.Select(item => item.Name));
        Assert.Contains("甲", data.Categories);
        Assert.Contains("乙", data.Categories);
        Assert.Equal(data.Categories.Count, data.Values.Count);
        Assert.All(data.Series, item =>
        {
            Assert.Equal(data.Categories.Count, item.Values.Count);
            Assert.Equal(data.Categories.Count, item.ValueLabels.Count);
        });

        Assert.Equal(2d, ValueOf(data, "按类别计数", "甲"));
        Assert.Equal(1d, ValueOf(data, "按类别计数", "乙"));
        Assert.Equal(4d, ValueOf(data, "数量合计（类别）", "甲"));
        Assert.Equal(2d, ValueOf(data, "数量合计（类别）", "乙"));
        Assert.Equal(4d, ValueOf(data, "甲类数量", "甲"));
        Assert.Equal(0d, ValueOf(data, "甲类数量", "乙"));

        var jiaOnly = data.Series.Single(item => item.Name == "甲类数量");
        Assert.Equal("", jiaOnly.ValueLabels[data.Categories.IndexOf("乙")]);
    }

    [Fact]
    public void Multiple_metrics_on_a_scalar_card_report_a_clear_error()
    {
        using var env = new TestEnv();
        var canvas = new DashboardCanvas
        {
            Id = "canvas_scalar", Name = "标量",
            Cards =
            {
                new DashboardCard
                {
                    Id = "card_scalar", Type = "metric",
                    MetricId = "m_by_cat", MetricIds = { "m_by_cat", "m_qty" }
                }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_scalar", Name = "标量", Canvases = { canvas } };
        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db);

        Assert.Contains("标量卡片只能绑定一个度量值", data["card_scalar"].Error);
    }

    [Fact]
    public void Multiple_table_value_columns_become_named_series()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_multi", Name = "多列序列表", SourceId = TestEnv.SourceId, GroupBy = "类别",
            Columns =
            {
                new TableColumn { Name = "数量", Kind = "agg", Agg = "sum", Field = "数量", Format = "0" },
                new TableColumn { Name = "条数", Kind = "agg", Agg = "count", Format = "#,##0" }
            }
        });

        var data = EvaluateCard(env, new DashboardCard
        {
            Id = "card_table_multi", Type = "chart", ChartType = "line", TableId = "tbl_multi",
            CategoryColumn = "类别", ValueColumns = { "数量", "条数" }
        });

        Assert.True(data.IsSeries);
        Assert.Equal(new[] { "数量", "条数" }, data.Series.Select(item => item.Name));
        Assert.Contains("甲", data.Categories);
        Assert.Contains("乙", data.Categories);
        Assert.Equal(4d, ValueOf(data, "数量", "甲"));
        Assert.Equal(2d, ValueOf(data, "数量", "乙"));
        Assert.Equal(2d, ValueOf(data, "条数", "甲"));
        Assert.Equal(1d, ValueOf(data, "条数", "乙"));
        Assert.Equal("4", data.Series[0].ValueLabels[data.Categories.IndexOf("甲")]);
        Assert.Equal("2", data.Series[1].ValueLabels[data.Categories.IndexOf("甲")]);
    }

    [Theory]
    [InlineData("bar")]
    [InlineData("barh")]
    [InlineData("line")]
    [InlineData("area")]
    public void Multi_series_chart_export_draws_each_series_and_legend(string chartType)
    {
        var dashboard = new DashboardDefinition { Id = "dash_export", Width = 800, Height = 400 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_export", Name = "导出", IsStart = true,
            Cards =
            {
                new DashboardCard
                {
                    Id = "card_export", Type = "chart", ChartType = chartType,
                    W = 520, H = 300, ShowLegend = true, ShowValues = false
                }
            }
        };
        dashboard.Canvases.Add(canvas);
        var metric = new DashboardMetricData
        {
            IsSeries = true,
            Categories = { "甲", "乙" },
            Values = { 4, 2 },
            ValueLabels = { "4", "2" },
            Series =
            {
                new DashboardSeriesData { Name = "销量", Values = { 4, 2 }, ValueLabels = { "4", "2" } },
                new DashboardSeriesData { Name = "利润", Values = { 6, 3 }, ValueLabels = { "6", "3" } }
            }
        };
        var data = new Dictionary<string, DashboardCardData>
        {
            ["card_export"] = new() { CardId = "card_export", Metric = metric }
        };

        var html = DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, card) => data.TryGetValue(card.Id, out var value) ? value : null,
            new Dictionary<string, string>(), navigation: false);

        Assert.Contains("销量", html);
        Assert.Contains("利润", html);
        Assert.Contains("#0d9488", html);
        Assert.Contains("#3b82f6", html);
        Assert.Contains("甲 · 销量", html);
        if (chartType is "line" or "area")
            Assert.Equal(2, Regex.Matches(html, "<polyline").Count);
        if (chartType == "area")
            Assert.Equal(2, Regex.Matches(html, "<polygon").Count);
        if (chartType == "barh")
            Assert.Contains("text-anchor=\"end\"", html);
    }

    [Fact]
    public void Dependencies_include_every_metric_of_a_multi_series_chart()
    {
        using var env = new TestEnv();
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_dep_a", Name = "依赖A", SourceId = TestEnv.SourceId, Agg = "count",
            Filters = { new FilterDefinition { Field = "类别", Operator = "=", Value = "{{p:cat_a}}" } }
        });
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_dep_b", Name = "依赖B", SourceId = TestEnv.SourceId, Agg = "sum", Field = "数量",
            GroupBy = "类别",
            Filters = { new FilterDefinition { Field = "类别", Operator = "=", Value = "{{p:cat_b}}" } }
        });
        var canvas = new DashboardCanvas
        {
            Id = "canvas_deps", Name = "依赖",
            Cards =
            {
                new DashboardCard
                {
                    Id = "card_multi_dep", Type = "chart", ChartType = "bar",
                    MetricIds = { "m_dep_a", "m_dep_b" }
                }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_deps", Name = "依赖", Canvases = { canvas } };

        var map = DashboardDependencies.Build(env.Store, dashboard);

        Assert.Equal(new[] { "cat_a", "cat_b" }, map["card_multi_dep"]);
    }
}
