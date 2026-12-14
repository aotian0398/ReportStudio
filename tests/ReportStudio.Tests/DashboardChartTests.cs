using ReportStudio.Dashboards;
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
    public void An_empty_series_still_reports_no_data()
    {
        var html = Render("gauge");

        Assert.Contains("暂无数据", html);
    }
}
