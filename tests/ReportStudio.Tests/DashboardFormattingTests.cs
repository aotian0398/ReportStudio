using ReportStudio.Dashboards;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

public class DashboardFormattingTests
{
    private static string Render(DashboardCard card, DashboardCardData data)
    {
        var dashboard = new DashboardDefinition
        {
            Id = "dash_format",
            Name = "格式",
            Width = 800,
            Height = 600,
            Canvases = { new DashboardCanvas { Id = "canvas_format", Name = "页", IsStart = true, Cards = { card } } }
        };
        return DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, _) => data, new Dictionary<string, string>(), navigation: false);
    }

    [Fact]
    public void Table_cards_apply_title_cell_alignment_and_hidden_columns()
    {
        var card = new DashboardCard
        {
            Id = "card_table",
            Type = "table",
            Title = "站点汇总",
            TitleAlign = "center",
            CellAlign = "right",
            HiddenColumns = { "类别" },
            FreezeColumns = 2,
            Padding = 0,
            W = 600,
            H = 400
        };
        var data = new DashboardCardData
        {
            Table = new DashboardTableData
            {
                Columns = { "名称", "类别", "数量" },
                Widths = { 180, 120, null },
                FreezeColumns = 2,
                Rows = { new List<string> { "A", "甲", "1" } },
                Colors = { new List<string?> { null, null, "FF0000" } },
                TotalRows = 1
            }
        };

        var html = Render(card, data);

        Assert.Contains("<div class=\"card-title\" style=\"text-align:center\">站点汇总</div>", html);
        Assert.DoesNotContain("类别", html);
        Assert.Contains("<th style=\"text-align:right;position:sticky;left:0px;z-index:3;background:#f8fafc\">名称</th>", html);
        Assert.Contains("<th style=\"text-align:right;position:sticky;left:180px;z-index:3;background:#f8fafc\">数量</th>", html);
        Assert.Contains("<td style=\"text-align:right;color:#FF0000;position:sticky;left:180px;z-index:2;background:#fff\">1</td>", html);
    }

    [Fact]
    public void Multi_series_legend_supports_position_and_border_offset()
    {
        var card = new DashboardCard
        {
            Id = "card_chart",
            Type = "chart",
            ChartType = "bar",
            Title = "趋势",
            TitleAlign = "right",
            ShowLegend = true,
            LegendPosition = "bottom",
            LegendOffset = 24,
            Padding = 0,
            W = 600,
            H = 400
        };
        var data = new DashboardCardData
        {
            Metric = new DashboardMetricData
            {
                IsSeries = true,
                Categories = { "甲", "乙" },
                Values = { 1, 2 },
                ValueLabels = { "1", "2" },
                Series =
                {
                    new DashboardSeriesData { Name = "系列一", Values = { 1, 2 }, ValueLabels = { "1", "2" } },
                    new DashboardSeriesData { Name = "系列二", Values = { 2, 1 }, ValueLabels = { "2", "1" } }
                }
            }
        };

        var html = Render(card, data);

        Assert.Contains("<div class=\"card-title\" style=\"text-align:right\">趋势</div>", html);
        // body height = 400 - 30 (title) = 370; one 16px legend row at bottom, 24px from border.
        Assert.Contains("<rect x=\"24\" y=\"330\" width=\"9\" height=\"9\" rx=\"2\"", html);
        Assert.Contains(">系列一</text>", html);
        Assert.Contains(">系列二</text>", html);
    }

    [Fact]
    public void Legend_offset_shorthand_parses_and_normalizes_per_edge_values()
    {
        var offsets = LegendOffsetParser.Resolve("l20-t10,r5,b15", 6);
        Assert.Equal(20, offsets.Left);
        Assert.Equal(10, offsets.Top);
        Assert.Equal(5, offsets.Right);
        Assert.Equal(15, offsets.Bottom);

        // Unspecified edges keep the fallback; case and separators are flexible.
        var partial = LegendOffsetParser.Resolve("L20-R8", 12);
        Assert.Equal(20, partial.Left);
        Assert.Equal(8, partial.Right);
        Assert.Equal(12, partial.Top);
        Assert.Equal(12, partial.Bottom);
        Assert.Equal("l20,t5,r8,b15", LegendOffsetParser.Normalize("b15 R8 l20-T5"));
        Assert.Equal(90, LegendOffsetParser.Resolve("l90", 6).Left);
        Assert.Equal(2000, LegendOffsetParser.Resolve("l9999", 6).Left);
        Assert.Equal("l2000", LegendOffsetParser.Normalize("l9999"));
        Assert.Null(LegendOffsetParser.Normalize("not-a-value"));

        var card = new DashboardCard
        {
            Id = "card_legend",
            Type = "chart",
            ChartType = "bar",
            Title = "趋势",
            ShowLegend = true,
            LegendPosition = "bottom",
            LegendOffsetSpec = "l20-t10-r30-b24",
            Padding = 0,
            W = 600,
            H = 400
        };
        var data = new DashboardCardData
        {
            Metric = new DashboardMetricData
            {
                IsSeries = true,
                Categories = { "甲", "乙" },
                Values = { 1, 2 },
                ValueLabels = { "1", "2" },
                Series =
                {
                    new DashboardSeriesData { Name = "系列一", Values = { 1, 2 }, ValueLabels = { "1", "2" } },
                    new DashboardSeriesData { Name = "系列二", Values = { 2, 1 }, ValueLabels = { "2", "1" } }
                }
            }
        };
        var html = Render(card, data);
        Assert.Contains("<rect x=\"20\" y=\"330\" width=\"9\" height=\"9\" rx=\"2\"", html);
    }

    [Fact]
    public void Pie_legend_supports_left_position_and_border_offset()
    {
        var card = new DashboardCard
        {
            Id = "card_pie",
            Type = "chart",
            ChartType = "pie",
            ShowLegend = true,
            LegendPosition = "left",
            LegendOffset = 30,
            Padding = 0,
            W = 600,
            H = 400
        };
        var data = new DashboardCardData
        {
            Metric = new DashboardMetricData
            {
                IsSeries = true,
                Categories = { "甲", "乙" },
                Values = { 60, 40 },
                ValueLabels = { "60", "40" }
            }
        };

        var html = Render(card, data);

        Assert.Contains("<rect x=\"30\" y=\"30\" width=\"9\" height=\"9\" rx=\"2\"", html);
        Assert.Contains("甲 60%", html);
        Assert.Contains("乙 40%", html);
    }
}
