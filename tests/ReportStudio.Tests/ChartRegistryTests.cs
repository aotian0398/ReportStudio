using ReportStudio.Charts;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

public sealed class ChartRegistryTests
{
    [Fact]
    public void Registry_declares_every_chart_type_with_capabilities()
    {
        Assert.Equal(13, ChartRegistry.All.Count);
        Assert.Equal(13, ChartRegistry.All.Select(item => item.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(ChartRegistry.All, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Id));
            Assert.False(string.IsNullOrWhiteSpace(item.Name));
            Assert.False(string.IsNullOrWhiteSpace(item.Category));
            Assert.False(string.IsNullOrWhiteSpace(item.DataShape));
            Assert.NotNull(item.Capabilities);
            Assert.True(item.Capabilities.SeriesMetric || item.Capabilities.TableColumns);
        });

        Assert.True(ChartRegistry.CapabilitiesFor("line").SmoothLine);
        Assert.False(ChartRegistry.CapabilitiesFor("bar").SmoothLine);
        Assert.True(ChartRegistry.CapabilitiesFor("barh").Horizontal);
        Assert.True(ChartRegistry.CapabilitiesFor("bar").MultiSeries);
        Assert.False(ChartRegistry.CapabilitiesFor("pie").MultiSeries);
        Assert.False(ChartRegistry.CapabilitiesFor("gauge").Legend);
        Assert.True(ChartRegistry.CapabilitiesFor("heatmap").SeriesColumn);
        Assert.True(ChartRegistry.IsPointChart("scatter"));
        Assert.True(ChartRegistry.IsPointChart("bubble"));
        Assert.False(ChartRegistry.IsPointChart("bar"));
        Assert.True(ChartRegistry.IsMatrixChart("heatmap"));
    }

    [Fact]
    public void Aliases_and_unknown_values_normalize_to_canonical_ids()
    {
        Assert.Equal("bar", ChartRegistry.Normalize("column"));
        Assert.Equal("barh", ChartRegistry.Normalize("horizontal-bar"));
        Assert.Equal("barh", ChartRegistry.Normalize("BarH"));
        Assert.Equal("donut", ChartRegistry.Normalize("doughnut"));
        Assert.Equal("donut", ChartRegistry.Normalize("donut-chart"));
        Assert.Equal("treemap", ChartRegistry.Normalize("tree-map"));
        Assert.Equal("scatter", ChartRegistry.Normalize("scatter_plot"));
        Assert.Equal("line", ChartRegistry.Normalize("line"));
        Assert.Equal("bar", ChartRegistry.Normalize(null));
        Assert.Equal("bar", ChartRegistry.Normalize(""));
        Assert.Equal("bar", ChartRegistry.Normalize("not-a-chart"));
        Assert.Null(ChartRegistry.Find("not-a-chart"));
        Assert.Same(ChartRegistry.All[0].Capabilities, ChartRegistry.CapabilitiesFor("not-a-chart"));
    }

    [Fact]
    public void Compat_layer_rewrites_legacy_card_configuration_idempotently()
    {
        var card = new DashboardCard
        {
            Id = "c1",
            Type = "CHART",
            ChartType = "column",
            LegendPosition = "somewhere",
            SeriesColors = null!,
            MetricIds = null!,
            ValueColumns = null!
        };

        Assert.True(ChartConfigCompat.NormalizeCard(card));
        Assert.Equal("chart", card.Type);
        Assert.Equal("bar", card.ChartType);
        Assert.Equal("auto", card.LegendPosition);
        Assert.NotNull(card.SeriesColors);
        Assert.NotNull(card.MetricIds);
        Assert.NotNull(card.ValueColumns);

        var again = new DashboardCard { Type = "chart", ChartType = "doughnut", LegendPosition = "TOP" };
        Assert.True(ChartConfigCompat.NormalizeCard(again));
        Assert.Equal("donut", again.ChartType);
        Assert.Equal("top", again.LegendPosition);
        Assert.False(ChartConfigCompat.NormalizeCard(again));

        // A card without an explicit chart type falls back to the default chart type.
        var missing = new DashboardCard { Type = "chart", ChartType = null };
        Assert.True(ChartConfigCompat.NormalizeCard(missing));
        Assert.Equal("bar", missing.ChartType);
    }

    [Fact]
    public void NormalizeDashboard_counts_changed_cards()
    {
        var dashboard = new DashboardDefinition
        {
            Id = "d1",
            Name = "兼容层",
            Canvases = new List<DashboardCanvas>
            {
                new()
                {
                    Id = "canvas",
                    Cards = new List<DashboardCard>
                    {
                        new() { Id = "a", Type = "chart", ChartType = "column" },
                        new() { Id = "b", Type = "chart", ChartType = "doughnut" },
                        new() { Id = "c", Type = "metric", ChartType = "bar" }
                    }
                }
            }
        };

        var changed = ChartConfigCompat.NormalizeDashboard(dashboard);
        Assert.Equal(2, changed);
        Assert.Equal("bar", dashboard.Canvases[0].Cards[0].ChartType);
        Assert.Equal("donut", dashboard.Canvases[0].Cards[1].ChartType);
        Assert.Equal(0, ChartConfigCompat.NormalizeDashboard(dashboard));
    }
}
