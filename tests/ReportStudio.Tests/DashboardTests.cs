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
        var xlsx = new XlsxService(env.Files);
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
    public void A_cross_filter_narrows_the_other_table_cards()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_xf",
            Name = "交叉过滤",
            SourceId = TestEnv.SourceId,
            Columns =
            {
                new TableColumn { Name = "类别", Kind = "field", Field = "类别" },
                new TableColumn { Name = "名称", Kind = "field", Field = "名称" }
            }
        });

        var dashboard = new DashboardDefinition { Id = "dash_xf", Width = 1200, Height = 700 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_xf",
            Name = "交叉过滤",
            IsStart = true,
            Cards =
            {
                new DashboardCard { Id = "card_src", Type = "table", TableId = "tbl_xf" },
                new DashboardCard { Id = "card_dst", Type = "table", TableId = "tbl_xf" }
            }
        };
        dashboard.Canvases.Add(canvas);

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db, null, false,
            new DashboardCrossFilter("card_src", "类别", "甲"));

        // The clicked card keeps every row; the other one is narrowed to 甲.
        Assert.Equal(3, data["card_src"].Table!.Rows.Count);
        Assert.Equal(2, data["card_dst"].Table!.Rows.Count);
        Assert.All(data["card_dst"].Table!.Rows, row => Assert.Equal("甲", row[0]));
    }

    [Fact]
    public void A_cross_filter_on_the_grouping_field_narrows_a_series_card()
    {
        using var env = new TestEnv();
        var canvas = new DashboardCanvas
        {
            Id = "canvas_xf3",
            Name = "页",
            IsStart = true,
            Cards =
            {
                new DashboardCard { Id = "card_chart", Type = "chart", ChartType = "bar", MetricId = "m_by_cat" },
                new DashboardCard { Id = "card_chart2", Type = "chart", ChartType = "bar", MetricId = "m_by_cat" }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_xf3", Width = 1200, Height = 700 };
        dashboard.Canvases.Add(canvas);

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db, null, false,
            new DashboardCrossFilter("card_chart", "类别", "甲"));

        Assert.Equal("类别", data["card_chart2"].Metric!.CategoryField);
        Assert.Equal(new[] { "甲" }, data["card_chart2"].Metric!.Categories);
        Assert.Equal(2, data["card_chart"].Metric!.Categories.Count);
    }

    [Fact]
    public void Table_cards_carry_column_widths_and_frozen_columns()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_wide",
            Name = "宽表",
            SourceId = TestEnv.SourceId,
            Columns =
            {
                new TableColumn { Name = "名称", Kind = "field", Field = "名称", Width = 180 },
                new TableColumn { Name = "类别", Kind = "field", Field = "类别" }
            }
        });

        var dashboard = new DashboardDefinition { Id = "dash_wide", Width = 1200, Height = 700 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_wide",
            Name = "页",
            IsStart = true,
            Cards =
            {
                new DashboardCard
                {
                    Id = "card_wide", Type = "table", TableId = "tbl_wide", FreezeColumns = 1
                }
            }
        };
        dashboard.Canvases.Add(canvas);

        using var db = new DuckDbSession();
        var table = Evaluator(env).Evaluate(dashboard, canvas, db)["card_wide"].Table!;

        Assert.Equal(1, table.FreezeColumns);
        Assert.Equal(2, table.Widths.Count);
        Assert.Equal(180, table.Widths[table.Columns.IndexOf("名称")]);
        Assert.Null(table.Widths[table.Columns.IndexOf("类别")]);
    }

    [Fact]
    public void Html_export_emits_colgroup_and_sticky_cells()
    {
        var dashboard = new DashboardDefinition { Id = "dash_wide2", Width = 800, Height = 400 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_wide2",
            Name = "页",
            IsStart = true,
            Cards = { new DashboardCard { Id = "card_wide2", Type = "table", TableId = "tbl_x" } }
        };
        dashboard.Canvases.Add(canvas);

        var data = new Dictionary<string, DashboardCardData>
        {
            ["card_wide2"] = new()
            {
                Table = new DashboardTableData
                {
                    Columns = { "名称", "类别", "数量" },
                    Widths = { 180, 120, null },
                    FreezeColumns = 2,
                    Rows = { new List<string> { "A", "甲", "1" } },
                    TotalRows = 1
                }
            }
        };

        var html = DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, card) => data.TryGetValue(card.Id, out var value) ? value : null,
            new Dictionary<string, string>(), navigation: false);

        Assert.Contains("<colgroup>", html);
        Assert.Contains("width:180px", html);
        Assert.Contains("position:sticky", html);
        Assert.Contains("left:180px", html);   // the second frozen column starts after the first
    }

    [Fact]
    public void Several_picks_are_unioned_in_table_cards()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_multi",
            Name = "多选",
            SourceId = TestEnv.SourceId,
            Columns = { new TableColumn { Name = "类别", Kind = "field", Field = "类别" } }
        });

        var dashboard = new DashboardDefinition { Id = "dash_multi", Width = 1200, Height = 700 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_multi",
            Name = "页",
            IsStart = true,
            Cards =
            {
                new DashboardCard { Id = "card_src", Type = "table", TableId = "tbl_multi" },
                new DashboardCard { Id = "card_dst", Type = "table", TableId = "tbl_multi" }
            }
        };
        dashboard.Canvases.Add(canvas);

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db, null, false,
            new DashboardCrossFilter("card_src", "类别", new[] { "甲", "乙" }));

        Assert.Equal(3, data["card_dst"].Table!.Rows.Count);
    }

    [Fact]
    public void Several_picks_reach_a_scalar_card_as_in_filter()
    {
        using var env = new TestEnv();
        var canvas = new DashboardCanvas
        {
            Id = "canvas_multi2",
            Name = "页",
            IsStart = true,
            Cards =
            {
                new DashboardCard { Id = "card_src", Type = "chart", ChartType = "bar", MetricId = "m_by_cat" },
                new DashboardCard
                {
                    Id = "card_kpi", Type = "metric", MetricId = "m_qty", FilterColumn = "类别"
                }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_multi2", Width = 1200, Height = 700 };
        dashboard.Canvases.Add(canvas);

        using var db = new DuckDbSession();
        var onlyJia = Evaluator(env).Evaluate(dashboard, canvas, db, null, false,
            new DashboardCrossFilter("card_src", "类别", "甲"));
        var both = Evaluator(env).Evaluate(dashboard, canvas, db, null, false,
            new DashboardCrossFilter("card_src", "类别", new[] { "甲", "乙" }));

        Assert.Equal(4d, onlyJia["card_kpi"].Metric!.Value);
        Assert.Equal(6d, both["card_kpi"].Metric!.Value);
    }

    [Fact]
    public void A_scalar_card_reacts_when_it_declares_the_filter_column()
    {
        using var env = new TestEnv();
        var canvas = new DashboardCanvas
        {
            Id = "canvas_scf",
            Name = "页",
            IsStart = true,
            Cards =
            {
                new DashboardCard { Id = "card_src", Type = "chart", ChartType = "bar", MetricId = "m_by_cat" },
                new DashboardCard
                {
                    Id = "card_kpi", Type = "metric", MetricId = "m_qty", FilterColumn = "类别"
                }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_scf", Width = 1200, Height = 700 };
        dashboard.Canvases.Add(canvas);

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db, null, false,
            new DashboardCrossFilter("card_src", "类别", "甲"));

        // 甲 rows are 1 + 3; without the pick the card would show 6.
        Assert.Equal(4d, data["card_kpi"].Metric!.Value);
    }

    [Fact]
    public void A_scalar_card_ignores_picks_on_another_column()
    {
        using var env = new TestEnv();
        var canvas = new DashboardCanvas
        {
            Id = "canvas_scf2",
            Name = "页",
            IsStart = true,
            Cards =
            {
                new DashboardCard { Id = "card_src", Type = "chart", ChartType = "bar", MetricId = "m_by_cat" },
                new DashboardCard
                {
                    Id = "card_kpi", Type = "metric", MetricId = "m_qty", FilterColumn = "名称"
                }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_scf2", Width = 1200, Height = 700 };
        dashboard.Canvases.Add(canvas);

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db, null, false,
            new DashboardCrossFilter("card_src", "类别", "甲"));

        Assert.Equal(6d, data["card_kpi"].Metric!.Value);
    }

    [Fact]
    public void A_scalar_card_without_a_filter_column_stays_unfiltered()
    {
        using var env = new TestEnv();
        var canvas = new DashboardCanvas
        {
            Id = "canvas_scf3",
            Name = "页",
            IsStart = true,
            Cards =
            {
                new DashboardCard { Id = "card_src", Type = "chart", ChartType = "bar", MetricId = "m_by_cat" },
                new DashboardCard { Id = "card_kpi", Type = "metric", MetricId = "m_qty" }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_scf3", Width = 1200, Height = 700 };
        dashboard.Canvases.Add(canvas);

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db, null, false,
            new DashboardCrossFilter("card_src", "类别", "甲"));

        Assert.Equal(6d, data["card_kpi"].Metric!.Value);
    }

    [Fact]
    public void A_cross_filter_on_an_unknown_column_changes_nothing()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_xf2",
            Name = "交叉过滤2",
            SourceId = TestEnv.SourceId,
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        });

        var dashboard = new DashboardDefinition { Id = "dash_xf2", Width = 1200, Height = 700 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_xf2",
            Name = "页",
            IsStart = true,
            Cards =
            {
                new DashboardCard { Id = "card_a", Type = "table", TableId = "tbl_xf2" },
                new DashboardCard { Id = "card_b", Type = "table", TableId = "tbl_xf2" }
            }
        };
        dashboard.Canvases.Add(canvas);

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db, null, false,
            new DashboardCrossFilter("card_a", "不存在", "x"));

        Assert.Equal(3, data["card_b"].Table!.Rows.Count);
    }

    [Fact]
    public void Table_card_applies_column_colour_presets()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_colour",
            Name = "着色表格",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            OrderBy = "数量",
            Descending = true,
            Columns =
            {
                new TableColumn
                {
                    Name = "数量", Kind = "agg", Agg = "sum", Field = "数量",
                    ColorRule = new TableColorRule { Preset = "rank-top", Count = 1, Color = "red" }
                },
                new TableColumn { Name = "条数", Kind = "agg", Agg = "count" }
            }
        });

        var dashboard = new DashboardDefinition { Id = "dash_colour", Width = 1200, Height = 700 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_colour",
            Name = "着色",
            IsStart = true,
            Cards = { new DashboardCard { Id = "card_colour", Type = "table", TableId = "tbl_colour" } }
        };
        dashboard.Canvases.Add(canvas);

        using var db = new DuckDbSession();
        var table = Evaluator(env).Evaluate(dashboard, canvas, db)["card_colour"].Table!;

        // 甲 = 1 + 3 = 4（第 1 名，红）；乙 = 2（不着色）；条数没有配规则
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(2, table.Colors.Count);
        var amount = table.Columns.IndexOf("数量");
        Assert.True(amount >= 0);
        var red = table.Rows.Select((row, i) => (Row: row, Index: i))
            .Where(item => table.Colors[item.Index][amount] == "FF0000")
            .ToList();
        Assert.Single(red);
        Assert.Equal("甲", red[0].Row[0]);

        var count = table.Columns.IndexOf("条数");
        Assert.All(table.Colors, row => Assert.Null(row[count]));
    }

    [Fact]
    public void Html_export_colours_table_cells()
    {
        var dashboard = new DashboardDefinition { Id = "dash_cell", Width = 800, Height = 400 };
        var canvas = new DashboardCanvas
        {
            Id = "canvas_cell",
            Name = "页",
            IsStart = true,
            Cards = { new DashboardCard { Id = "card_cell", Type = "table", TableId = "tbl_cell" } }
        };
        dashboard.Canvases.Add(canvas);

        var data = new Dictionary<string, DashboardCardData>
        {
            ["card_cell"] = new()
            {
                Table = new DashboardTableData
                {
                    Columns = { "类别", "数量" },
                    Rows = { new List<string> { "甲", "4" }, new List<string> { "乙", "2" } },
                    Colors = { new List<string?> { null, "FF0000" }, new List<string?> { null, null } },
                    TotalRows = 2
                }
            }
        };

        var html = DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, card) => data.TryGetValue(card.Id, out var value) ? value : null,
            new Dictionary<string, string>(), navigation: false);

        Assert.Contains("color:#FF0000", html);
        Assert.Contains("<td>甲</td>", html);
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

    // ------------------------------------------------------------ table-driven charts

    private static TableDefinition SeriesTable(string id = "tbl_series") => new()
    {
        Id = id,
        Name = "序列表",
        SourceId = TestEnv.SourceId,
        GroupBy = "类别",
        Columns = { new TableColumn { Name = "数量", Kind = "agg", Agg = "sum", Field = "数量" } }
    };

    [Fact]
    public void Bar_chart_can_read_a_category_and_value_column_from_a_table()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(SeriesTable());

        var canvas = new DashboardCanvas
        {
            Id = "canvas_bar",
            Name = "表格图表",
            Cards =
            {
                new DashboardCard
                {
                    Id = "card_bar", Type = "chart", ChartType = "bar", TableId = "tbl_series",
                    CategoryColumn = "类别", ValueColumn = "数量", Format = "#,##0"
                }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_bar", Name = "表格图表", Canvases = { canvas } };

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db);

        var card = data["card_bar"];
        Assert.Null(card.Error);
        var bar = card.Metric!;
        Assert.True(bar.IsSeries);
        Assert.Equal("类别", bar.XAxis);
        Assert.Equal("数量", bar.YAxis);
        Assert.Equal(2, bar.Categories.Count);
        var byCategory = bar.Categories.Zip(bar.Values).ToDictionary(pair => pair.First, pair => pair.Second);
        Assert.Equal(4d, byCategory["甲"]);   // 甲: 数量 1 + 3
        Assert.Equal(2d, byCategory["乙"]);
        Assert.Equal(2, bar.ValueLabels.Count);
    }

    [Fact]
    public void Table_chart_falls_back_to_the_first_text_and_numeric_columns()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(SeriesTable());

        var canvas = new DashboardCanvas
        {
            Id = "canvas_auto",
            Name = "自动列",
            Cards = { new DashboardCard { Id = "card_auto", Type = "chart", ChartType = "line", TableId = "tbl_series" } }
        };
        var dashboard = new DashboardDefinition { Id = "dash_auto", Name = "自动列", Canvases = { canvas } };

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db);

        Assert.Null(data["card_auto"].Error);
        Assert.Equal("类别", data["card_auto"].Metric!.XAxis);
        Assert.Equal("数量", data["card_auto"].Metric!.YAxis);
    }

    [Fact]
    public void Table_chart_without_a_numeric_column_reports_a_clear_error()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_text_only",
            Name = "纯文本表",
            SourceId = TestEnv.SourceId,
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        });

        var canvas = new DashboardCanvas
        {
            Id = "canvas_text",
            Name = "无数值",
            Cards = { new DashboardCard { Id = "card_text", Type = "chart", ChartType = "bar", TableId = "tbl_text_only" } }
        };
        var dashboard = new DashboardDefinition { Id = "dash_text", Name = "无数值", Canvases = { canvas } };

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db);

        Assert.Contains("没有可用的数值列", data["card_text"].Error);
    }

    [Fact]
    public void Param_card_default_is_passed_to_cards_and_its_value_is_returned()
    {
        using var env = new TestEnv();
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_param",
            Name = "分类计数",
            SourceId = TestEnv.SourceId,
            Agg = "count",
            Filters = { new FilterDefinition { Field = "类别", Operator = "=", Value = "{{p:category}}" } }
        });

        var canvas = new DashboardCanvas
        {
            Id = "canvas_param",
            Name = "参数",
            Cards =
            {
                new DashboardCard
                {
                    Id = "card_input", Type = "param", ParamName = "category", ParamLabel = "类别",
                    ParamInput = "select", ParamOptions = { "甲", "乙" }, ParamDefault = "甲"
                },
                new DashboardCard { Id = "card_kpi", Type = "metric", MetricId = "m_param" }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_param", Name = "参数看板", Canvases = { canvas } };

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db);

        Assert.Null(data["card_input"].Error);
        Assert.Equal("甲", data["card_input"].ParamValue);   // default applies when Params is empty
        Assert.Equal("2", data["card_kpi"].Metric!.Display);

        dashboard.Params["category"] = "乙";
        var changed = Evaluator(env).Evaluate(dashboard, canvas, db);
        Assert.Equal("乙", changed["card_input"].ParamValue);
        Assert.Equal("1", changed["card_kpi"].Metric!.Display);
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
    public void Text_card_placeholders_resolve_to_metric_values()
    {
        using var env = new TestEnv();
        var dashboard = SampleDashboard();
        var card = dashboard.Canvases[0].Cards[3]; // text card
        card.Text = "共 {{total}} 台，甲类 {{jia}}，缺失 {{missing}}";
        card.Placeholders.Add(new DashboardTextPlaceholder { Key = "total", MetricId = "m_count", Prefix = "[", Suffix = "]" });
        card.Placeholders.Add(new DashboardTextPlaceholder { Key = "jia", MetricId = "m_jia", Format = "0.00" });
        card.Placeholders.Add(new DashboardTextPlaceholder { Key = "missing", MetricId = "m_does_not_exist" });

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, dashboard.Canvases[0], db);

        Assert.Null(data["card_text"].Error);
        Assert.Equal("[3]", data["card_text"].Placeholders["total"]);
        Assert.Equal("2.00", data["card_text"].Placeholders["jia"]);
        Assert.Equal("—", data["card_text"].Placeholders["missing"]); // a missing metric renders as a dash, not an error
    }

    [Fact]
    public void Scatter_and_bubble_cards_read_points_from_a_table()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_points",
            Name = "散点表",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            Columns =
            {
                new TableColumn { Name = "数量", Kind = "agg", Agg = "sum", Field = "数量" },
                new TableColumn { Name = "条数", Kind = "agg", Agg = "count" }
            }
        });

        var canvas = new DashboardCanvas
        {
            Id = "canvas_points",
            Name = "散点",
            Cards =
            {
                new DashboardCard
                {
                    Id = "card_scatter", Type = "chart", ChartType = "scatter", TableId = "tbl_points",
                    XColumn = "条数", YColumn = "数量", LabelColumn = "类别"
                },
                new DashboardCard
                {
                    Id = "card_bubble", Type = "chart", ChartType = "bubble", TableId = "tbl_points",
                    XColumn = "条数", YColumn = "数量", SizeColumn = "条数", LabelColumn = "类别"
                }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_points", Name = "散点看板", Canvases = { canvas } };

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db);

        var scatter = data["card_scatter"].Metric;
        Assert.NotNull(scatter);
        Assert.Equal("条数", scatter!.XAxis);
        Assert.Equal("数量", scatter.YAxis);

        // Group order follows DuckDB's collation, so look the points up by label.
        var byLabel = scatter.Points.ToDictionary(p => p.Label);
        Assert.Equal(2, byLabel.Count);
        Assert.Equal(2, byLabel["甲"].X);   // 甲: 2 rows
        Assert.Equal(4, byLabel["甲"].Y);   // 甲: 数量 1 + 3
        Assert.Equal(1, byLabel["乙"].X);

        var bubble = data["card_bubble"].Metric;
        Assert.NotNull(bubble);
        Assert.Equal("条数", bubble!.SizeAxis);
        var bubbleByLabel = bubble.Points.ToDictionary(p => p.Label);
        Assert.Equal(2, bubbleByLabel["甲"].Size);
        Assert.True(bubbleByLabel["甲"].Size > bubbleByLabel["乙"].Size);
    }

    [Fact]
    public void Html_export_marks_transparent_cards_padding_and_placeholders()
    {
        var dashboard = new DashboardDefinition { Id = "dash_t", Name = "透明", Width = 600, Height = 400 };
        dashboard.Canvases.Add(new DashboardCanvas
        {
            Id = "c1",
            Name = "总览",
            IsStart = true,
            Cards =
            {
                new DashboardCard
                {
                    Id = "card_text", Type = "text", Text = "共 {{total}} 台",
                    Transparent = true, Padding = 24,
                    Placeholders = { new DashboardTextPlaceholder { Key = "total", MetricId = "m_count" } }
                }
            }
        });
        var data = new Dictionary<string, DashboardCardData>(StringComparer.OrdinalIgnoreCase)
        {
            ["card_text"] = new()
            {
                CardId = "card_text",
                Placeholders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["total"] = "3" }
            }
        };

        var html = DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, card) => data.GetValueOrDefault(card.Id), new Dictionary<string, string>(), navigation: false);

        Assert.Contains("background:transparent", html);
        Assert.Contains("padding:24px", html);
        Assert.Contains("共 3 台", html);
    }

    [Fact]
    public void Html_export_renders_horizontal_bars_and_scatter_points()
    {
        var dashboard = new DashboardDefinition { Id = "dash_c", Name = "图表", Width = 600, Height = 400 };
        dashboard.Canvases.Add(new DashboardCanvas
        {
            Id = "c1",
            Name = "总览",
            IsStart = true,
            Cards =
            {
                new DashboardCard { Id = "card_barh", Type = "chart", ChartType = "barh", Title = "横向" },
                new DashboardCard { Id = "card_scatter", Type = "chart", ChartType = "scatter", Title = "散点" }
            }
        });
        var data = new Dictionary<string, DashboardCardData>(StringComparer.OrdinalIgnoreCase)
        {
            ["card_barh"] = new()
            {
                CardId = "card_barh",
                Metric = new DashboardMetricData
                {
                    IsSeries = true,
                    Categories = new List<string> { "甲", "乙" },
                    Values = new List<double> { 2, 1 },
                    ValueLabels = new List<string> { "2", "1" }
                }
            },
            ["card_scatter"] = new()
            {
                CardId = "card_scatter",
                Metric = new DashboardMetricData
                {
                    IsSeries = true,
                    // The evaluator fills Categories/Values from the points; the renderer's
                    // "no data" guard reads Values, so mirror that shape here.
                    Categories = new List<string> { "甲", "乙" },
                    Values = new List<double> { 4, 2 },
                    ValueLabels = new List<string> { "4", "2" },
                    Points = new List<DashboardPointData>
                    {
                        new() { Label = "甲", X = 2, Y = 4 },
                        new() { Label = "乙", X = 1, Y = 2 }
                    }
                }
            }
        };

        var html = DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, card) => data.GetValueOrDefault(card.Id), new Dictionary<string, string>(), navigation: false);

        Assert.Contains("横向", html);
        Assert.Contains("<circle", html);                  // scatter points
        Assert.Contains("甲", html);
        Assert.Contains("<rect", html);                    // horizontal bars

        // barh puts the categories on the left (end-anchored); a vertical bar chart labels the
        // category axis with text-anchor="middle".
        var series = new DashboardCardData
        {
            CardId = "card",
            Metric = new DashboardMetricData
            {
                IsSeries = true,
                Categories = new List<string> { "甲", "乙" },
                Values = new List<double> { 2, 1 },
                ValueLabels = new List<string> { "2", "1" }
            }
        };

        var barh = RenderSingleChart("barh", series);
        Assert.Contains("text-anchor=\"end\"", barh);
        Assert.DoesNotContain("text-anchor=\"middle\"", barh);

        var bar = RenderSingleChart("bar", series);
        Assert.Contains("text-anchor=\"middle\"", bar);
    }

    /// <summary>Renders a single chart card so a chart type's markup can be asserted in isolation.</summary>
    private static string RenderSingleChart(string chartType, DashboardCardData data)
    {
        var dashboard = new DashboardDefinition { Id = "dash_one", Name = "单图", Width = 600, Height = 400 };
        dashboard.Canvases.Add(new DashboardCanvas
        {
            Id = "c1",
            Name = "总览",
            IsStart = true,
            Cards = { new DashboardCard { Id = "card", Type = "chart", ChartType = chartType } }
        });

        return DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, card) => string.Equals(card.Id, "card", StringComparison.OrdinalIgnoreCase) ? data : null,
            new Dictionary<string, string>(), navigation: false);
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

    [Fact]
    public void Enum_parameter_card_defaults_to_all()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_dash_enum", Name = "站点", Project = "默认项目", Type = "enum",
            Options = { "甲", "乙" }
        });
        var canvas = new DashboardCanvas
        {
            Id = "canvas_enum", Name = "枚举",
            Cards = { new DashboardCard { Id = "card_enum", Type = "param", ParamName = "站点", ParamInput = "select" } }
        };
        var dashboard = new DashboardDefinition { Id = "dash_enum", Name = "枚举看板", Canvases = { canvas } };

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db);

        Assert.Equal(SqlText.AllValue, data["card_enum"].ParamValue);
        Assert.Equal(SqlText.AllValue, data["card_enum"].ParamOptions[0]);
        Assert.Contains("甲", data["card_enum"].ParamOptions);
    }

    [Fact]
    public void Multi_select_parameter_card_reports_its_values()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_sites", Name = "站点", Project = "默认项目", Type = "enum", Multiple = true,
            Options = { "A", "B" }
        });
        var canvas = new DashboardCanvas
        {
            Id = "canvas_multi",
            Name = "多选",
            Cards = { new DashboardCard { Id = "card_sites", Type = "param", ParamName = "站点" } }
        };
        var dashboard = new DashboardDefinition { Id = "dash_multi", Name = "多选看板", Canvases = { canvas } };
        dashboard.Params["站点"] = "[\"A\",\"B\"]";

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db);

        Assert.True(data["card_sites"].ParamMultiple);
        Assert.Equal(new[] { "A", "B" }, data["card_sites"].ParamValues);
    }

    [Fact]
    public void Evaluate_can_target_a_single_card()
    {
        using var env = new TestEnv();
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_single", Name = "单卡", SourceId = TestEnv.SourceId, Agg = "count"
        });
        var canvas = new DashboardCanvas
        {
            Id = "canvas_single",
            Name = "单卡",
            Cards =
            {
                new DashboardCard { Id = "card_a", Type = "metric", MetricId = "m_single" },
                new DashboardCard { Id = "card_b", Type = "metric", MetricId = "m_single" }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_single", Name = "单卡", Canvases = { canvas } };

        using var db = new DuckDbSession();
        var data = Evaluator(env).Evaluate(dashboard, canvas, db, new[] { "card_b" });

        Assert.False(data.ContainsKey("card_a"));
        Assert.Equal("3", data["card_b"].Metric!.Display);
    }

    [Fact]
    public void Dependencies_map_cards_to_the_parameters_they_read()
    {
        using var env = new TestEnv();
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_filtered", Name = "带参数", SourceId = TestEnv.SourceId, Agg = "count",
            Filters = { new FilterDefinition { Field = "类别", Operator = "=", Value = "{{p:cat}}" } }
        });
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_plain", Name = "无参数", SourceId = TestEnv.SourceId, Agg = "count"
        });
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_param", Name = "参数表", SourceId = TestEnv.SourceId,
            Sql = "SELECT * FROM \"ds_test\" WHERE \"类别\" = {{p:cat}}"
        });

        var canvas = new DashboardCanvas
        {
            Id = "canvas_deps",
            Name = "依赖",
            Cards =
            {
                new DashboardCard { Id = "card_input", Type = "param", ParamName = "cat" },
                new DashboardCard { Id = "card_filtered", Type = "metric", MetricId = "m_filtered" },
                new DashboardCard { Id = "card_plain", Type = "metric", MetricId = "m_plain" },
                new DashboardCard { Id = "card_table", Type = "table", TableId = "tbl_param" }
            }
        };
        var dashboard = new DashboardDefinition { Id = "dash_deps", Name = "依赖", Canvases = { canvas } };

        var map = DashboardDependencies.Build(env.Store, dashboard);

        Assert.Equal(new[] { "cat" }, map["card_input"]);
        Assert.Equal(new[] { "cat" }, map["card_filtered"]);
        Assert.Empty(map["card_plain"]);
        Assert.Equal(new[] { "cat" }, map["card_table"]);
    }

    [Fact]
    public void Card_results_are_reused_within_the_cache_ttl_and_can_be_bypassed()
    {
        using var env = new TestEnv();
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_cache", Name = "缓存", SourceId = TestEnv.SourceId, Agg = "count"
        });
        var canvas = new DashboardCanvas
        {
            Id = "canvas_cache",
            Name = "缓存",
            Cards = { new DashboardCard { Id = "card_cache", Type = "metric", MetricId = "m_cache" } }
        };
        var dashboard = new DashboardDefinition { Id = "dash_cache", Name = "缓存", Canvases = { canvas } };

        var xlsx = new XlsxService(env.Files);
        var evaluator = new DashboardEvaluator(env.Store, new MetricEngine(env.Store, xlsx),
            new TableEngine(env.Store, xlsx), null, "test-" + Guid.NewGuid().ToString("N"));

        using var db = new DuckDbSession();
        var first = evaluator.Evaluate(dashboard, canvas, db);
        var second = evaluator.Evaluate(dashboard, canvas, db);
        var bypass = evaluator.Evaluate(dashboard, canvas, db, null, bypassCache: true);

        Assert.Same(first["card_cache"], second["card_cache"]);          // 命中缓存
        Assert.NotSame(first["card_cache"], bypass["card_cache"]);       // 显式刷新绕开缓存
        Assert.Equal("3", first["card_cache"].Metric!.Display);
    }
}
