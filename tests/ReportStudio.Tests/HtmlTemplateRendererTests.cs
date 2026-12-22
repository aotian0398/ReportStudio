using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public class HtmlTemplateRendererTests
{
    private static (HtmlTemplateRenderer Renderer, Func<string, MetricDefinition?> Metric, Func<string, TableDefinition?> Table) Create(TestEnv env)
    {
        var xlsx = new XlsxService(env.Files);
        var renderer = new HtmlTemplateRenderer(new MetricEngine(env.Store, xlsx), new TableEngine(env.Store, xlsx), env.Store);
        return (renderer,
            id => env.Store.Metrics.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)),
            id => env.Store.Tables.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void Replaces_parameters_in_both_forms()
    {
        using var env = new TestEnv();
        var (renderer, metric, table) = Create(env);

        var html = renderer.Render(
            "<h1>{{params.title}}</h1><p>{{title}}</p><p>{{metric.m_count}}</p>",
            metric, table,
            new Dictionary<string, string> { ["title"] = "月度报告" },
            new List<string>());

        Assert.Equal("<h1>月度报告</h1><p>月度报告</p><p>3</p>", html);
    }

    [Fact]
    public void Series_metric_renders_its_summary()
    {
        using var env = new TestEnv();
        var (renderer, metric, table) = Create(env);

        var html = renderer.Render("<p>{{metric.m_by_cat}}</p>", metric, table, null, new List<string>());

        Assert.Contains("2 个分类", html);
    }

    [Fact]
    public void Table_placeholder_becomes_an_html_table()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_names",
            Name = "名单",
            SourceId = TestEnv.SourceId,
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        });
        var (renderer, metric, table) = Create(env);

        var html = renderer.Render("<div>{{table.tbl_names}}</div>", metric, table, null, new List<string>());

        Assert.Contains("<table", html);
        Assert.Contains("<th>名称</th>", html);
        Assert.Contains("<td>A</td>", html);
        Assert.Contains("<td>C</td>", html);
        Assert.DoesNotContain("{{table.", html);
    }

    [Fact]
    public void Layout_placeholder_renders_merged_table_layout()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_layout_tag",
            Name = "布局名单",
            SourceId = TestEnv.SourceId,
            Columns =
            {
                new TableColumn { Name = "名称", Field = "名称" },
                new TableColumn { Name = "类别", Field = "类别" }
            }
        });
        env.Store.TableLayouts.Add(new ReportTableLayout
        {
            Id = "layout_tag",
            Name = "布局标签",
            TableId = "tbl_layout_tag",
            Columns =
            {
                new TableLayoutColumn { Id = "c1", Width = 120 },
                new TableLayoutColumn { Id = "c2", Width = 80 }
            },
            Rows =
            {
                new TableLayoutRow
                {
                    Id = "r1", Kind = "header",
                    Cells =
                    {
                        new TableLayoutCell { Col = 0, RowSpan = 2, Text = "名称" },
                        new TableLayoutCell { Col = 1, Text = "类别" }
                    }
                },
                new TableLayoutRow
                {
                    Id = "r2", Kind = "detail",
                    Cells =
                    {
                        new TableLayoutCell { Col = 0, Kind = "field", Field = "名称" },
                        new TableLayoutCell { Col = 1, Kind = "field", Field = "类别", RowSpanGroup = "类别" }
                    }
                }
            }
        });
        var (renderer, metric, table) = Create(env);
        var warnings = new List<string>();

        var html = renderer.Render("<div>{{layout.layout_tag}}</div>", metric, table, null, warnings);

        Assert.Contains("class=\"layout-table\"", html);
        Assert.Contains(">A<", html);
        Assert.Contains(">类别<", html);
        Assert.DoesNotContain("{{layout.", html);
        Assert.DoesNotContain(warnings, warning => warning.Contains("不存在") || warning.Contains("失败"));
    }

    [Fact]
    public void Missing_metric_is_reported_and_replaced()
    {
        using var env = new TestEnv();
        var (renderer, metric, table) = Create(env);
        var warnings = new List<string>();

        var html = renderer.Render("<p>{{metric.nope}}</p>", metric, table, null, warnings);

        Assert.Contains("[缺失度量:nope]", html);
        Assert.Contains(warnings, w => w.Contains("nope"));
    }

    [Fact]
    public void Missing_table_is_reported_and_replaced()
    {
        using var env = new TestEnv();
        var (renderer, metric, table) = Create(env);
        var warnings = new List<string>();

        var html = renderer.Render("<p>{{table.nope}}</p>", metric, table, null, warnings);

        Assert.Contains("[缺失表格:nope]", html);
        Assert.Contains(warnings, w => w.Contains("nope"));
    }

    [Fact]
    public void Summary_escapes_template_name_and_warnings()
    {
        var html = HtmlTemplateRenderer.BuildSummary("<报告>", new Dictionary<string, string> { ["a"] = "b" },
            new[] { "警告 <2>" });

        Assert.Contains("&lt;报告&gt;", html);
        Assert.Contains("警告 &lt;2&gt;", html);
    }
}
