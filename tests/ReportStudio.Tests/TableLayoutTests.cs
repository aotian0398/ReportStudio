using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Dashboards;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public class TableLayoutTests
{
    private static TableData BuildSampleTable()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_layout",
            Name = "布局数据",
            Project = "测试项目",
            SourceId = TestEnv.SourceId,
            Columns =
            {
                new TableColumn { Name = "名称", Field = "名称" },
                new TableColumn { Name = "类别", Field = "类别" },
                new TableColumn { Name = "数量", Field = "数量" }
            }
        };
        var engine = new TableEngine(env.Store, new XlsxService(env.Files));
        using var db = new DuckDbSession();
        return engine.Build(definition, db, null);
    }

    private static ReportTableLayout SampleLayout() => new()
    {
        Id = "layout_sample",
        Name = "分组布局",
        TableId = "tbl_layout",
        Columns =
        {
            new TableLayoutColumn { Id = "c1", Width = 140 },
            new TableLayoutColumn { Id = "c2", Width = 120 },
            new TableLayoutColumn { Id = "c3", Width = 100 }
        },
        Rows =
        {
            new TableLayoutRow
            {
                Id = "r1", Kind = "header",
                Cells =
                {
                    new TableLayoutCell { Col = 0, RowSpan = 2, Text = "名称", Bold = true, Align = "center" },
                    new TableLayoutCell { Col = 1, ColSpan = 2, Text = "明细", Bold = true, Align = "center" }
                }
            },
            new TableLayoutRow
            {
                Id = "r2", Kind = "header",
                Cells =
                {
                    new TableLayoutCell { Col = 1, Text = "类别", Bold = true, Align = "center" },
                    new TableLayoutCell { Col = 2, Text = "数量", Bold = true, Align = "center" }
                }
            },
            new TableLayoutRow
            {
                Id = "r3", Kind = "detail",
                Cells =
                {
                    new TableLayoutCell { Col = 0, Kind = "field", Field = "名称" },
                    new TableLayoutCell { Col = 1, Kind = "field", Field = "类别", RowSpanGroup = "类别" },
                    new TableLayoutCell { Col = 2, Kind = "field", Field = "数量", Align = "right" }
                }
            },
            new TableLayoutRow
            {
                Id = "r4", Kind = "subtotal", GroupBy = "类别",
                Cells =
                {
                    new TableLayoutCell { Col = 0, Text = "小计" },
                    new TableLayoutCell { Col = 1, Text = "" },
                    new TableLayoutCell { Col = 2, Kind = "aggregate", Field = "数量", Agg = "sum", Align = "right" }
                }
            },
            new TableLayoutRow
            {
                Id = "r5", Kind = "summary",
                Cells =
                {
                    new TableLayoutCell { Col = 0, Text = "合计" },
                    new TableLayoutCell { Col = 1, Text = "" },
                    new TableLayoutCell { Col = 2, Kind = "aggregate", Field = "数量", Agg = "sum", Align = "right" }
                }
            },
            new TableLayoutRow
            {
                Id = "r6", Kind = "footer",
                Cells =
                {
                    new TableLayoutCell { Col = 0, ColSpan = 3, Text = "备注：单位：台" }
                }
            }
        }
    };

    [Fact]
    public void Layout_resolves_merged_headers_group_merges_subtotals_summary_and_footer()
    {
        var table = BuildSampleTable();
        var fullData = table.Rows.Where((_, index) => index != table.SummaryRowIndex).ToList();
        var resolved = new ReportTableLayoutEngine().Resolve(
            SampleLayout(), table, table.Rows, table.SummaryRowIndex, fullData);

        Assert.Empty(resolved.Warnings);
        // header + 3 details + 2 subtotals + summary + footer = 9 rows
        Assert.Equal(9, resolved.Rows.Count);
        Assert.Equal("header", resolved.Rows[0].Kind);
        Assert.Equal("header", resolved.Rows[1].Kind);

        // Multi-row header: 名称 spans rows, 明细 spans two columns.
        Assert.Equal(2, resolved.Rows[0].Cells.Count);
        Assert.Equal(2, resolved.Rows[0].Cells[0].RowSpan);
        Assert.Equal("名称", resolved.Rows[0].Cells[0].Text);
        Assert.Equal(2, resolved.Rows[0].Cells[1].ColSpan);
        Assert.Equal("明细", resolved.Rows[0].Cells[1].Text);
        Assert.Equal(2, resolved.Rows[1].Cells.Count);
        Assert.DoesNotContain(resolved.Rows[1].Cells, cell => cell.Text == "名称");
        Assert.Equal(new[] { "类别", "数量" }, resolved.Rows[1].Cells.Select(cell => cell.Text));

        // Detail rows grouped by 类别: 甲 has A and C so its category cell spans two rows.
        var detailRows = resolved.Rows.Where(row => row.Kind == "detail").ToList();
        Assert.Equal(3, detailRows.Count);
        Assert.Equal(new[] { "A", "C", "B" }, detailRows.Select(row => row.Cells[0].Text));
        var firstCategory = detailRows[0].Cells.Single(cell => cell.Text == "甲");
        Assert.Equal(2, firstCategory.RowSpan);
        Assert.DoesNotContain(detailRows[1].Cells, cell => cell.Text == "甲");
        Assert.Contains(detailRows[2].Cells, cell => cell.Text == "乙" && cell.RowSpan == 1);

        // Group subtotals and grand summary are calculated per group / full data.
        var subtotalA = resolved.Rows.First(row => row.Kind == "subtotal");
        Assert.Equal("小计", subtotalA.Cells[0].Text);
        Assert.Equal("4", subtotalA.Cells[2].Text);
        var subtotalB = resolved.Rows.Where(row => row.Kind == "subtotal").Skip(1).First();
        Assert.Equal("2", subtotalB.Cells[2].Text);
        var summary = resolved.Rows.Single(row => row.Kind == "summary");
        Assert.Equal("合计", summary.Cells[0].Text);
        Assert.Equal("6", summary.Cells[2].Text);

        // Footer keeps its colspan and sits after the summary.
        var footer = resolved.Rows[^1];
        Assert.Equal("footer", footer.Kind);
        Assert.Equal(3, footer.Cells.Single().ColSpan);
        Assert.Equal("备注：单位：台", footer.Cells.Single().Text);
    }

    [Fact]
    public void Layout_uses_page_rows_for_detail_but_full_data_for_summary()
    {
        var table = BuildSampleTable();
        var fullData = table.Rows.Where((_, index) => index != table.SummaryRowIndex).ToList();
        // A page showing only B (row 2) and C (row 3).
        var pageRows = fullData.Skip(1).Take(2).ToList();
        var resolved = new ReportTableLayoutEngine().Resolve(
            SampleLayout(), table, pageRows, -1, fullData);

        var details = resolved.Rows.Where(row => row.Kind == "detail").ToList();
        Assert.Equal(new[] { "B", "C" }, details.Select(row => row.Cells[0].Text));
        var subtotals = resolved.Rows.Where(row => row.Kind == "subtotal").ToList();
        Assert.Equal(new[] { "2", "3" }, subtotals.Select(row => row.Cells[2].Text));
        Assert.Equal("6", resolved.Rows.Single(row => row.Kind == "summary").Cells[2].Text);
    }

    [Fact]
    public void Layout_exports_xlsx_docx_and_html()
    {
        var table = BuildSampleTable();
        var fullData = table.Rows.Where((_, index) => index != table.SummaryRowIndex).ToList();
        var resolved = new ReportTableLayoutEngine().Resolve(
            SampleLayout(), table, table.Rows, table.SummaryRowIndex, fullData);

        var xlsx = TableLayoutExporter.ToXlsx(resolved, "分组布局");
        using (var stream = new MemoryStream(xlsx))
        using (var workbook = new XLWorkbook(stream))
        {
            var sheet = workbook.Worksheets.First();
            Assert.Equal("名称", sheet.Cell(1, 1).GetString());
            Assert.Equal("明细", sheet.Cell(1, 2).GetString());
            Assert.True(sheet.MergedRanges.Count >= 2);
            Assert.Contains(sheet.CellsUsed(), cell => cell.GetString() == "合计");
        }

        var docx = TableLayoutExporter.ToDocx(resolved, "分组布局");
        using (var stream = new MemoryStream(docx))
        using (var document = WordprocessingDocument.Open(stream, false))
        {
            var bodyText = document.MainDocumentPart?.Document.Body?.InnerText ?? "";
            Assert.Contains("分组布局", bodyText);
            Assert.Contains("名称", bodyText);
            Assert.Contains("合计", bodyText);
            Assert.Contains("备注：单位：台", bodyText);
        }

        var html = System.Text.Encoding.UTF8.GetString(
            TableLayoutExporter.ToHtml(resolved, "分组布局"));
        Assert.Contains("class=\"layout-table\"", html);
        Assert.Contains("rowspan=\"2\"", html);
        Assert.Contains("合计", html);
    }

    [Fact]
    public void Docx_template_replaces_layout_tag_with_word_table()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_layout_docx",
            Name = "布局Word数据",
            SourceId = TestEnv.SourceId,
            Columns =
            {
                new TableColumn { Name = "名称", Field = "名称" },
                new TableColumn { Name = "数量", Field = "数量" }
            }
        });
        env.Store.TableLayouts.Add(new ReportTableLayout
        {
            Id = "layout_docx",
            Name = "布局Word",
            TableId = "tbl_layout_docx",
            Columns =
            {
                new TableLayoutColumn { Id = "c1", Width = 120 },
                new TableLayoutColumn { Id = "c2", Width = 80 }
            },
            Rows =
            {
                new TableLayoutRow
                {
                    Id = "r1", Kind = "detail",
                    Cells =
                    {
                        new TableLayoutCell { Col = 0, Kind = "field", Field = "名称" },
                        new TableLayoutCell { Col = 1, Kind = "field", Field = "数量", Align = "right" }
                    }
                },
                new TableLayoutRow
                {
                    Id = "r2", Kind = "summary",
                    Cells =
                    {
                        new TableLayoutCell { Col = 0, Text = "合计" },
                        new TableLayoutCell { Col = 1, Kind = "aggregate", Field = "数量", Agg = "sum" }
                    }
                }
            }
        });

        var path = env.PathOf("layout_template.docx");
        using (var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new Run(new Text("前"))),
                new Paragraph(new Run(new Text("{{layout.layout_docx}}"))),
                new Paragraph(new Run(new Text("后")))));
            main.Document.Save();
        }

        var xlsx = new XlsxService(env.Files);
        var renderer = new DocxRenderer(env.Store, xlsx, new MetricEngine(env.Store, xlsx), new TableEngine(env.Store, xlsx));
        var warnings = new List<string>();
        var bytes = renderer.Render(path, null, warnings);
        using var stream = new MemoryStream(bytes);
        using var output = WordprocessingDocument.Open(stream, false);
        var body = output.MainDocumentPart?.Document.Body;
        Assert.NotNull(body);
        var table = Assert.Single(body!.Descendants<Table>());
        Assert.Contains("A", table.InnerText);
        Assert.Contains("B", table.InnerText);
        Assert.Contains("C", table.InnerText);
        Assert.Contains("合计", table.InnerText);
        Assert.Contains("6", table.InnerText);
        Assert.DoesNotContain("{{layout.", body.InnerText);
        Assert.DoesNotContain(warnings, warning => warning.Contains("不存在") || warning.Contains("失败"));
    }

    [Fact]
    public void Dashboard_renderer_uses_resolved_layout_grid()
    {
        var table = BuildSampleTable();
        var fullData = table.Rows.Where((_, index) => index != table.SummaryRowIndex).ToList();
        var resolved = new ReportTableLayoutEngine().Resolve(
            SampleLayout(), table, table.Rows, table.SummaryRowIndex, fullData);
        var dashboard = new DashboardDefinition
        {
            Id = "dash_layout",
            Name = "布局",
            Width = 800,
            Height = 600,
            Canvases =
            {
                new DashboardCanvas
                {
                    Id = "canvas_layout", Name = "页", IsStart = true,
                    Cards = { new DashboardCard { Id = "card_layout", Type = "table", Title = "分组表", Padding = 0, W = 600, H = 400 } }
                }
            }
        };
        var data = new DashboardCardData
        {
            CardId = "card_layout",
            Table = new DashboardTableData
            {
                Layout = resolved,
                DataRowCount = 3,
                DisplayedDataRows = 3,
                StartRow = 1,
                TotalRows = 3
            }
        };
        var html = DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
            (_, _) => data, new Dictionary<string, string>(), navigation: false);

        Assert.Contains("class=\"layout-table\"", html);
        Assert.Contains("rowspan=\"2\"", html);
        Assert.Contains("colspan=\"2\"", html);
        Assert.Contains("colspan=\"3\"", html);
        Assert.Contains("合计", html);
        Assert.Contains("备注：单位：台", html);
        Assert.DoesNotContain("class=\"table-note\"", html);
    }

    [Theory]
    [InlineData("sum", "6")]
    [InlineData("avg", "2")]
    [InlineData("min", "1")]
    [InlineData("max", "3")]
    [InlineData("count", "3")]
    [InlineData("countDistinct", "2")]
    public void Layout_aggregate_modes_work_in_summary(string agg, string expected)
    {
        var layout = new ReportTableLayout
        {
            Columns = { new TableLayoutColumn { Id = "c1", Width = 120 } },
            Rows =
            {
                new TableLayoutRow { Id = "r1", Kind = "detail", Cells = { new TableLayoutCell { Col = 0, Kind = "field", Field = "名称" } } },
                new TableLayoutRow { Id = "r2", Kind = "summary", Cells = { new TableLayoutCell { Col = 0, Kind = "aggregate", Field = agg == "countDistinct" ? "类别" : "数量", Agg = agg } } }
            }
        };
        var table = BuildSampleTable();
        var fullData = table.Rows.Where((_, index) => index != table.SummaryRowIndex).ToList();
        var resolved = new ReportTableLayoutEngine().Resolve(layout, table, table.Rows, table.SummaryRowIndex, fullData);
        Assert.Equal(expected, resolved.Rows.Single(row => row.Kind == "summary").Cells[0].Text);
    }
}
