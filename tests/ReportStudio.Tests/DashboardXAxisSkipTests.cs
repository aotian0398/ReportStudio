using ReportStudio.Dashboards;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

public class DashboardXAxisSkipTests
{
    private static Dictionary<string, DashboardCardData> SeriesData()
    {
        var categories = Enumerable.Range(0, 10).Select(i => $"C{i}").ToList();
        var values = Enumerable.Range(1, 10).Select(i => (double)i).ToList();
        var metric = new DashboardMetricData
        {
            IsSeries = true,
            Categories = categories,
            Values = values,
            ValueLabels = values.Select(v => v.ToString("0")).ToList(),
        };
        return new Dictionary<string, DashboardCardData>
        {
            ["card_x"] = new() { CardId = "card_x", Metric = metric }
        };
    }

    private static string Render(string chartType, int skip, DashboardMetricData? metric = null)
    {
        var dashboard = new DashboardDefinition { Id = "dash_x", Width = 800, Height = 400 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_x", Name = "页", IsStart = true,
            Cards =
            {
                new DashboardCard
                {
                    Id = "card_x", Type = "chart", ChartType = chartType,
                    W = 520, H = 280, XAxisSkip = skip, ShowLegend = false, ShowValues = false
                }
            }
        };
        dashboard.Canvases.Add(canvas);
        var data = metric is null
            ? SeriesData()
            : new Dictionary<string, DashboardCardData>
            {
                ["card_x"] = new() { CardId = "card_x", Metric = metric }
            };
        return DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, card) => data.TryGetValue(card.Id, out var value) ? value : null,
            new Dictionary<string, string>(), navigation: false);
    }

    [Theory]
    [InlineData("bar")]
    [InlineData("line")]
    [InlineData("area")]
    [InlineData("waterfall")]
    public void Default_skip_zero_shows_every_x_axis_category(string chartType)
    {
        var html = Render(chartType, 0);

        for (var i = 0; i < 10; i++)
            Assert.Contains($">C{i}</text>", html);
    }

    [Theory]
    [InlineData("bar")]
    [InlineData("line")]
    [InlineData("area")]
    [InlineData("waterfall")]
    public void X_axis_skip_hides_the_requested_number_of_labels(string chartType)
    {
        var html = Render(chartType, 2); // show C0, C3, C6, C9

        foreach (var shown in new[] { 0, 3, 6, 9 })
            Assert.Contains($">C{shown}</text>", html);
        foreach (var hidden in new[] { 1, 2, 4, 5, 7, 8 })
            Assert.DoesNotContain($">C{hidden}</text>", html);
    }

    [Fact]
    public void Heatmap_x_labels_use_the_same_skip_setting()
    {
        var metric = new DashboardMetricData
        {
            IsSeries = true,
            Categories = { "C0", "C1", "C2", "C3", "C4", "C5" },
            RowCategories = { "R0" },
            Values = { 1, 2, 3, 4, 5, 6 },
            HeatCells =
            {
                new DashboardHeatCell { X = 0, Y = 0, Value = 1, Label = "v1" },
                new DashboardHeatCell { X = 1, Y = 0, Value = 2, Label = "v2" },
                new DashboardHeatCell { X = 2, Y = 0, Value = 3, Label = "v3" },
                new DashboardHeatCell { X = 3, Y = 0, Value = 4, Label = "v4" },
                new DashboardHeatCell { X = 4, Y = 0, Value = 5, Label = "v5" },
                new DashboardHeatCell { X = 5, Y = 0, Value = 6, Label = "v6" }
            }
        };

        var html = Render("heatmap", 2, metric);

        Assert.Contains(">C0</text>", html);
        Assert.Contains(">C3</text>", html);
        Assert.DoesNotContain(">C1</text>", html);
        Assert.DoesNotContain(">C2</text>", html);
        Assert.DoesNotContain(">C4</text>", html);
        Assert.DoesNotContain(">C5</text>", html);
    }
}
