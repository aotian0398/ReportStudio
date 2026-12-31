using ReportStudio.Dashboards;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

public class DashboardDesignTests
{
    // ------------------------------------------------------------ theme tokens

    [Fact]
    public void Empty_theme_normalises_to_null()
    {
        Assert.Null(DashboardThemeRules.Normalize(null));
        Assert.Null(DashboardThemeRules.Normalize(new DashboardTheme
        {
            Primary = "", Surface = "not-a-colour", FontFamily = "comic", ChartColors = { "red" }
        }));
    }

    [Fact]
    public void Theme_normalisation_cleans_colours_radius_font_and_palette()
    {
        var theme = DashboardThemeRules.Normalize(new DashboardTheme
        {
            Primary = " #ABC ",
            Surface = "#F1F5F9",
            Border = "rgb(1,2,3)",
            Radius = 999,
            Shadow = false,
            FontFamily = "SERIF",
            ChartColors = { "#111111", "nope", "#222222" }
        });

        Assert.NotNull(theme);
        Assert.Equal("#aabbcc", theme!.Primary);
        Assert.Equal("#f1f5f9", theme.Surface);
        Assert.Null(theme.Border);
        Assert.Equal(48, theme.Radius);
        Assert.False(theme.Shadow);
        Assert.Equal("serif", theme.FontFamily);
        Assert.Equal(new[] { "#111111", "#222222" }, theme.ChartColors);
    }

    [Fact]
    public void Theme_padding_is_clamped_and_counted_as_a_set_token()
    {
        var theme = DashboardThemeRules.Normalize(new DashboardTheme { Padding = 999 });
        Assert.NotNull(theme);
        Assert.Equal(DashboardThemeRules.MaxPadding, theme!.Padding);
        Assert.Null(DashboardThemeRules.Normalize(new DashboardTheme { Padding = null }));
    }

    [Fact]
    public void Curated_theme_presets_are_complete_normalised_and_readable()
    {
        Assert.Equal(4, DashboardThemePresets.All.Count);
        Assert.Equal(DashboardThemePresets.All.Count,
            DashboardThemePresets.All.Select(preset => preset.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (var preset in DashboardThemePresets.All)
        {
            var normalized = DashboardThemeRules.Normalize(preset.Tokens);
            Assert.NotNull(normalized);
            Assert.NotNull(normalized!.Primary);
            Assert.NotNull(normalized.Surface);
            Assert.NotNull(normalized.Background);
            Assert.NotNull(normalized.Text);
            Assert.NotNull(normalized.Border);
            Assert.NotNull(normalized.Radius);
            Assert.NotNull(normalized.Padding);
            Assert.Equal(DashboardThemeRules.MaxChartColors, normalized.ChartColors.Count);
            // Text on the card surface must stay readable (WCAG AA for normal text).
            Assert.True(DashboardThemeRules.ContrastRatio(normalized.Surface, normalized.Text) >= DashboardThemeRules.MinTextContrast,
                $"preset {preset.Key} has low text contrast");
        }

        Assert.Equal("business", DashboardThemePresets.Find("business")!.Key);
        Assert.Equal("cockpit", DashboardThemePresets.Find("深色驾驶舱")!.Key);
        Assert.Null(DashboardThemePresets.Find("neon"));
    }

    [Fact]
    public void Theme_chart_palette_starts_with_primary_and_is_overlaid_by_chart_colours()
    {
        var defaults = DashboardThemeRules.ResolveChartColors(null);
        Assert.Equal(DashboardThemeRules.DefaultChartColors[0], defaults[0]);
        Assert.Equal(DashboardThemeRules.DefaultChartColors.Length, defaults.Count);

        var withPrimary = DashboardThemeRules.ResolveChartColors(new DashboardTheme { Primary = "#2563eb" });
        Assert.Equal("#2563eb", withPrimary[0]);
        Assert.Equal(DashboardThemeRules.DefaultChartColors[1], withPrimary[1]);

        var explicitPalette = DashboardThemeRules.ResolveChartColors(new DashboardTheme
        {
            Primary = "#2563eb",
            ChartColors = { "#101010", "#202020" }
        });
        Assert.Equal("#101010", explicitPalette[0]);
        Assert.Equal("#202020", explicitPalette[1]);
        Assert.Equal(DashboardThemeRules.DefaultChartColors[2], explicitPalette[2]);
    }

    [Fact]
    public void Contrast_ink_picks_dark_text_on_light_surfaces_and_light_text_on_dark_ones()
    {
        Assert.Equal("#111827", DashboardThemeRules.ContrastInk("#ffffff"));
        Assert.Equal("#111827", DashboardThemeRules.ContrastInk("#f1f5f9"));
        Assert.Equal("#ffffff", DashboardThemeRules.ContrastInk("#0f172a"));
        Assert.Equal("#ffffff", DashboardThemeRules.ContrastInk("#1e293b"));
    }

    private static DashboardDefinition ThemeDashboard()
    {
        var first = new DashboardCanvas
        {
            Id = "c1",
            Name = "第一页",
            IsStart = true,
            Cards =
            {
                new DashboardCard { Id = "kpi", Type = "metric", X = 10, Y = 10, W = 300, H = 160 },
                new DashboardCard
                {
                    Id = "chart", Type = "chart", X = 10, Y = 200, W = 560, H = 340,
                    ChartColor = "#000000", SeriesColors = { "#000000" }
                },
                new DashboardCard { Id = "note", Type = "text", X = 10, Y = 560, W = 300, H = 100, Transparent = true, Text = "说明" }
            }
        };
        var second = new DashboardCanvas
        {
            Id = "c2",
            Name = "第二页",
            Cards =
            {
                new DashboardCard { Id = "kpi2", Type = "metric", X = 10, Y = 10, W = 300, H = 160 },
                new DashboardCard { Id = "chart2", Type = "chart", X = 10, Y = 200, W = 560, H = 340 }
            }
        };
        return new DashboardDefinition
        {
            Id = "dash_theme",
            Name = "主题测试",
            Width = 1280,
            Height = 800,
            Background = "#eef2f6",
            BackgroundMode = "theme",
            Canvases = { first, second }
        };
    }

    private static DashboardTheme FullTheme() => new()
    {
        Primary = "#2563eb",
        Background = "#f1f5f9",
        Surface = "#ffffff",
        Border = "#e2e8f0",
        Radius = 14,
        Padding = 18,
        Shadow = false,
        FontFamily = "sans",
        ChartColors = { "#2563eb", "#38bdf8", "#f59e0b" }
    };

    [Fact]
    public void Applying_theme_to_the_whole_report_styles_cards_and_canvas_background()
    {
        var dashboard = ThemeDashboard();

        var applied = DashboardThemeApplier.Apply(dashboard, FullTheme());

        Assert.Equal(5, applied);
        Assert.Equal("custom", dashboard.BackgroundMode);
        Assert.Equal("#f1f5f9", dashboard.Background);

        var kpi = dashboard.Canvases[0].Cards.Single(c => c.Id == "kpi");
        Assert.Equal("custom", kpi.BackgroundMode);
        Assert.Equal("#ffffff", kpi.Background);
        Assert.Equal("custom", kpi.BorderMode);
        Assert.Equal("#e2e8f0", kpi.BorderColor);
        Assert.Equal("custom", kpi.TextColorMode);
        Assert.Equal("#111827", kpi.Color);           // no Text token: contrast ink for the white surface
        Assert.Equal(14, kpi.CornerRadius);
        Assert.Equal(18, kpi.Padding);
        Assert.False(kpi.Shadow);
        Assert.Equal("sans", kpi.FontFamily);

        var chart = dashboard.Canvases[0].Cards.Single(c => c.Id == "chart");
        Assert.Equal("#2563eb", chart.ChartColor);
        Assert.Equal(DashboardThemeRules.DefaultChartColors.Length, chart.SeriesColors.Count);
        Assert.Equal(new[] { "#2563eb", "#38bdf8", "#f59e0b" }, chart.SeriesColors.Take(3));

        var note = dashboard.Canvases[0].Cards.Single(c => c.Id == "note");
        Assert.Null(note.BackgroundMode);              // transparent card keeps no background
        Assert.Equal(14, note.CornerRadius);
        Assert.Equal(18, note.Padding);
        Assert.Equal("sans", note.FontFamily);

        // The second canvas is restyled too.
        Assert.Equal(14, dashboard.Canvases[1].Cards.Single(c => c.Id == "kpi2").CornerRadius);
        Assert.Equal("#2563eb", dashboard.Canvases[1].Cards.Single(c => c.Id == "chart2").ChartColor);
    }

    [Fact]
    public void Explicit_text_token_wins_over_the_automatic_contrast_ink()
    {
        var dashboard = ThemeDashboard();
        var theme = FullTheme();
        theme.Surface = "#0f172a";
        theme.Text = "#e2e8f0";

        DashboardThemeApplier.Apply(dashboard, theme);

        var kpi = dashboard.Canvases[0].Cards.Single(c => c.Id == "kpi");
        Assert.Equal("#e2e8f0", kpi.Color);

        var chart = dashboard.Canvases[0].Cards.Single(c => c.Id == "chart");
        Assert.Equal("#e2e8f0", chart.Color);
    }

    [Fact]
    public void Applying_theme_to_one_canvas_leaves_other_canvases_and_canvas_background_alone()
    {
        var dashboard = ThemeDashboard();

        var applied = DashboardThemeApplier.Apply(dashboard, FullTheme(), canvasId: "c1");

        Assert.Equal(3, applied);
        Assert.Equal("theme", dashboard.BackgroundMode);       // whole-report background token not applied
        Assert.Equal("#eef2f6", dashboard.Background);
        Assert.Equal(14, dashboard.Canvases[0].Cards.Single(c => c.Id == "kpi").CornerRadius);
        Assert.Equal(10, dashboard.Canvases[1].Cards.Single(c => c.Id == "kpi2").CornerRadius);
        Assert.Null(dashboard.Canvases[1].Cards.Single(c => c.Id == "chart2").ChartColor);
    }

    [Fact]
    public void Applying_theme_to_explicit_card_ids_only_touches_those_cards()
    {
        var dashboard = ThemeDashboard();

        var applied = DashboardThemeApplier.Apply(dashboard, new DashboardTheme { Radius = 4 }, cardIds: new[] { "kpi", "chart2" });

        Assert.Equal(2, applied);
        Assert.Equal(4, dashboard.Canvases[0].Cards.Single(c => c.Id == "kpi").CornerRadius);
        Assert.Equal(10, dashboard.Canvases[0].Cards.Single(c => c.Id == "chart").CornerRadius);
        Assert.Equal(4, dashboard.Canvases[1].Cards.Single(c => c.Id == "chart2").CornerRadius);
        Assert.Equal(10, dashboard.Canvases[1].Cards.Single(c => c.Id == "kpi2").CornerRadius);
        Assert.Null(dashboard.Canvases[1].Cards.Single(c => c.Id == "chart2").ChartColor);
        Assert.Null(dashboard.Canvases[0].Cards.Single(c => c.Id == "kpi").ChartColor);
    }

    [Fact]
    public void Radius_only_theme_does_not_touch_colours_or_chart_palette()
    {
        var dashboard = ThemeDashboard();

        var applied = DashboardThemeApplier.Apply(dashboard, new DashboardTheme { Radius = 6 });

        Assert.Equal(5, applied);
        var chart = dashboard.Canvases[0].Cards.Single(c => c.Id == "chart");
        Assert.Equal(6, chart.CornerRadius);
        Assert.Equal("#000000", chart.ChartColor);
        Assert.Equal(new[] { "#000000" }, chart.SeriesColors);
        var kpi = dashboard.Canvases[0].Cards.Single(c => c.Id == "kpi");
        Assert.Null(kpi.BackgroundMode);
        Assert.Equal("#ffffff", kpi.Background);
    }

    // ------------------------------------------------------------ grid layout engine

    private static DashboardCard Card(string id, string type, double x = 0, double y = 0, double w = 300, double h = 160) =>
        new() { Id = id, Type = type, X = x, Y = y, W = w, H = h };

    private static void AssertNoOverlap(IReadOnlyDictionary<string, DashboardRect> rects)
    {
        var list = rects.ToList();
        for (var i = 0; i < list.Count; i++)
        for (var j = i + 1; j < list.Count; j++)
        {
            var a = list[i].Value;
            var b = list[j].Value;
            var overlapX = a.X < b.X + b.W - 0.01 && b.X < a.X + a.W - 0.01;
            var overlapY = a.Y < b.Y + b.H - 0.01 && b.Y < a.Y + a.H - 0.01;
            Assert.False(overlapX && overlapY, $"{list[i].Key} overlaps {list[j].Key}");
        }
    }

    private static void AssertInside(IReadOnlyDictionary<string, DashboardRect> rects, double width, double height)
    {
        foreach (var (id, rect) in rects)
        {
            Assert.True(rect.X >= 0 && rect.Y >= 0, $"{id} starts outside the canvas");
            Assert.True(rect.X + rect.W <= width + 0.01, $"{id} overflows the right edge");
            Assert.True(rect.Y + rect.H <= height + 0.01, $"{id} overflows the bottom edge");
            Assert.True(rect.W > 0 && rect.H > 0, $"{id} has a non-positive size");
        }
    }

    [Fact]
    public void Empty_or_invalid_input_returns_no_placements()
    {
        Assert.Empty(DashboardLayoutEngine.Arrange(null, 1280, 800));
        Assert.Empty(DashboardLayoutEngine.Arrange(Array.Empty<DashboardCard>(), 1280, 800));
        Assert.Empty(DashboardLayoutEngine.Arrange(new[] { Card("a", "metric") }, 0, 800));
    }

    [Fact]
    public void Four_kpi_cards_form_one_aligned_row_that_fills_the_usable_width()
    {
        var cards = new[]
        {
            Card("k1", "metric", 10, 500, 300, 150),
            Card("k2", "metric", 700, 200, 300, 170),
            Card("k3", "metric", 100, 100, 300, 160),
            Card("k4", "metric", 900, 300, 300, 160)
        };

        var rects = DashboardLayoutEngine.Arrange(cards, 1280, 800);

        Assert.Equal(4, rects.Count);
        AssertNoOverlap(rects);
        AssertInside(rects, 1280, 800);

        var row = rects.Values.ToList();
        Assert.All(row, rect => Assert.Equal(row[0].Y, rect.Y));
        Assert.All(row, rect => Assert.Equal(row[0].H, rect.H));
        Assert.Equal(24, row.Min(rect => rect.X));
        Assert.Equal(1280 - 24, row.Max(rect => rect.X + rect.W), 3);
        // Equal spans -> equal widths with one gutter between neighbours.
        var ordered = row.OrderBy(rect => rect.X).ToList();
        for (var i = 0; i < ordered.Count - 1; i++)
            Assert.Equal(16, ordered[i + 1].X - (ordered[i].X + ordered[i].W), 3);
    }

    [Fact]
    public void Charts_share_a_row_and_a_table_takes_a_full_row()
    {
        var cards = new[]
        {
            Card("title", "text", 0, 0, 1200, 60),
            Card("c1", "chart", 0, 80, 560, 320),
            Card("c2", "chart", 600, 90, 560, 320),
            Card("tbl", "table", 0, 420, 600, 360)
        };

        var rects = DashboardLayoutEngine.Arrange(cards, 1280, 900);

        AssertNoOverlap(rects);
        AssertInside(rects, 1280, 900);
        Assert.Equal(24, rects["tbl"].X);
        Assert.Equal(1280 - 48, rects["tbl"].W, 3);
        Assert.Equal(rects["c1"].Y, rects["c2"].Y);
        Assert.Equal(rects["c1"].H, rects["c2"].H);
        Assert.True(rects["tbl"].Y >= rects["c1"].Y + rects["c1"].H);
        Assert.True(rects["c1"].Y >= rects["title"].Y + rects["title"].H);
    }

    [Fact]
    public void Reading_order_is_preserved_and_the_result_is_deterministic()
    {
        var cards = new[]
        {
            Card("bottom", "chart", 900, 500, 300, 200),
            Card("top_right", "metric", 660, 100, 300, 150),
            Card("top_left", "metric", 20, 100, 300, 150),
            Card("middle", "table", 0, 300, 600, 300)
        };

        var first = DashboardLayoutEngine.Arrange(cards, 1280, 1000);
        var second = DashboardLayoutEngine.Arrange(cards, 1280, 1000);

        Assert.Equal(first.Count, second.Count);
        foreach (var (id, rect) in first) Assert.Equal(rect, second[id]);
        Assert.Equal(first["top_left"].Y, first["top_right"].Y);
        Assert.True(first["top_left"].X < first["top_right"].X);
        Assert.True(first["middle"].Y > first["top_left"].Y);
        Assert.True(first["bottom"].Y > first["middle"].Y);
    }

    [Fact]
    public void Rows_are_scaled_down_to_fit_a_short_canvas()
    {
        var cards = new[]
        {
            Card("a", "table", 0, 0, 1200, 420),
            Card("b", "chart", 0, 0, 600, 360),
            Card("c", "chart", 0, 0, 600, 360),
            Card("d", "table", 0, 0, 1200, 420),
            Card("e", "chart", 0, 0, 600, 300)
        };

        var rects = DashboardLayoutEngine.Arrange(cards, 1280, 320);

        Assert.Equal(5, rects.Count);
        AssertNoOverlap(rects);
        AssertInside(rects, 1280, 320);
        Assert.True(rects.Values.Max(rect => rect.Y + rect.H) <= 320);
        Assert.True(rects["a"].H < 420);
    }

    [Fact]
    public void Tiny_canvases_still_produce_rectangles_inside_the_canvas()
    {
        var cards = new[]
        {
            Card("a", "metric", 0, 0, 300, 160),
            Card("b", "chart", 0, 0, 560, 340),
            Card("c", "chart", 0, 0, 560, 340),
            Card("d", "table", 0, 0, 600, 380)
        };

        var rects = DashboardLayoutEngine.Arrange(cards, 320, 240);

        Assert.Equal(4, rects.Count);
        AssertNoOverlap(rects);
        AssertInside(rects, 320, 240);
    }

    [Fact]
    public void Plan_rows_control_order_and_relative_spans_and_unplanned_cards_are_appended()
    {
        var cards = new[]
        {
            Card("kpi", "metric", 10, 400, 300, 160),
            Card("trend", "chart", 10, 10, 560, 340),
            Card("rank", "chart", 600, 10, 560, 340),
            Card("note", "text", 10, 600, 360, 100)
        };
        var plan = new DashboardLayoutPlan
        {
            Rows =
            {
                new DashboardLayoutRow { Height = 120, Cards = { new DashboardLayoutItem { CardId = "kpi", Span = 12 } } },
                new DashboardLayoutRow
                {
                    Cards =
                    {
                        new DashboardLayoutItem { CardId = "trend", Span = 8 },
                        new DashboardLayoutItem { CardId = "rank", Span = 4 }
                    }
                }
            }
        };

        var rects = DashboardLayoutEngine.Arrange(cards, 1280, 900, null, plan);

        Assert.Equal(4, rects.Count);
        AssertNoOverlap(rects);
        AssertInside(rects, 1280, 900);

        // Row 1: explicit height 120, full width.
        Assert.Equal(120, rects["kpi"].H);
        Assert.Equal(1280 - 48, rects["kpi"].W, 3);
        Assert.Equal(24, rects["kpi"].Y);

        // Row 2: the two charts share a row in the order given by the plan, split 2:1.
        Assert.Equal(rects["trend"].Y, rects["rank"].Y);
        Assert.Equal(rects["trend"].H, rects["rank"].H);
        Assert.True(rects["trend"].X < rects["rank"].X);
        Assert.InRange(rects["trend"].W / rects["rank"].W, 1.98, 2.02);
        Assert.True(rects["trend"].Y > rects["kpi"].Y + rects["kpi"].H);

        // The unplanned note is appended in its own automatic row below the planned rows.
        Assert.True(rects["note"].Y > rects["trend"].Y + rects["trend"].H);
        Assert.Equal(24, rects["note"].X);
    }

    [Fact]
    public void Plan_can_list_cards_in_a_different_order_than_the_current_geometry()
    {
        var cards = new[]
        {
            Card("top", "chart", 10, 10, 600, 300),
            Card("bottom", "chart", 10, 400, 600, 300)
        };
        var plan = new DashboardLayoutPlan
        {
            Rows = { new DashboardLayoutRow { Cards = { new DashboardLayoutItem { CardId = "bottom", Span = 6 }, new DashboardLayoutItem { CardId = "top", Span = 6 } } } }
        };

        var rects = DashboardLayoutEngine.Arrange(cards, 1280, 800, null, plan);

        Assert.Equal(rects["bottom"].Y, rects["top"].Y);
        Assert.True(rects["bottom"].X < rects["top"].X);
    }

    [Fact]
    public void Plan_ignores_unknown_card_ids_and_still_places_every_card()
    {
        var cards = new[] { Card("a", "metric", 0, 0, 300, 150), Card("b", "chart", 0, 0, 560, 320) };
        var plan = new DashboardLayoutPlan
        {
            Rows = { new DashboardLayoutRow { Cards = { new DashboardLayoutItem { CardId = "missing", Span = 6 }, new DashboardLayoutItem { CardId = "a", Span = 4 } } } }
        };

        var rects = DashboardLayoutEngine.Arrange(cards, 1280, 800, null, plan);

        Assert.Equal(2, rects.Count);
        AssertNoOverlap(rects);
        AssertInside(rects, 1280, 800);
    }

    [Fact]
    public void Plan_with_only_unknown_ids_falls_back_to_the_automatic_arrangement()
    {
        var cards = new[] { Card("a", "metric", 0, 0, 300, 150), Card("b", "chart", 0, 0, 560, 320) };
        var auto = DashboardLayoutEngine.Arrange(cards, 1280, 800);
        var plan = new DashboardLayoutPlan
        {
            Rows = { new DashboardLayoutRow { Cards = { new DashboardLayoutItem { CardId = "nope" } } } }
        };

        var planned = DashboardLayoutEngine.Arrange(cards, 1280, 800, null, plan);

        Assert.Equal(auto.Count, planned.Count);
        foreach (var (id, rect) in auto) Assert.Equal(rect, planned[id]);
    }

    [Fact]
    public void Planned_rows_are_still_scaled_to_fit_a_short_canvas()
    {
        var cards = new[]
        {
            Card("a", "chart", 0, 0, 600, 500),
            Card("b", "chart", 0, 0, 600, 500),
            Card("c", "table", 0, 0, 1200, 500)
        };
        var plan = new DashboardLayoutPlan
        {
            Rows =
            {
                new DashboardLayoutRow { Cards = { new DashboardLayoutItem { CardId = "a", Span = 12 } } },
                new DashboardLayoutRow { Cards = { new DashboardLayoutItem { CardId = "b", Span = 12 } } },
                new DashboardLayoutRow { Cards = { new DashboardLayoutItem { CardId = "c", Span = 12 } } }
            }
        };

        var rects = DashboardLayoutEngine.Arrange(cards, 1280, 360, null, plan);

        Assert.Equal(3, rects.Count);
        AssertNoOverlap(rects);
        AssertInside(rects, 1280, 360);
    }

    [Fact]
    public void Unknown_card_types_still_get_a_sensible_span()
    {
        var cards = new[]
        {
            Card("a", "widget", 0, 0, 300, 160),
            Card("b", "widget", 400, 0, 300, 160)
        };

        var rects = DashboardLayoutEngine.Arrange(cards, 1280, 600);

        Assert.Equal(2, rects.Count);
        AssertNoOverlap(rects);
        AssertInside(rects, 1280, 600);
        Assert.Equal(rects["a"].Y, rects["b"].Y);
    }
}
