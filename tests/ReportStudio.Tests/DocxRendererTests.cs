using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public class DocxRendererTests
{
    private static DocxRenderer Renderer(TestEnv env)
    {
        var xlsx = new XlsxService(env.Files);
        return new DocxRenderer(env.Store, xlsx, new MetricEngine(env.Store, xlsx), new TableEngine(env.Store, xlsx));
    }

    private static void WriteTemplate(string path)
    {
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = document.AddMainDocumentPart();
        var body = new Body();

        // Inline metric deliberately split across runs, the way Word often stores it.
        body.Append(new Paragraph(
            new Run(new Text("合计 ") { Space = SpaceProcessingModeValues.Preserve }),
            new Run(new Text("{{m:")),
            new Run(new Text("m_count}}")),
            new Run(new Text(" 条"))));

        body.Append(new Paragraph(new Run(new Text("统计周期：{{p:period}}"))));

        var row = new TableRow(
            Cell("{{#t:ds_test}}{{t:ds_test.__index}}"),
            Cell("{{t:ds_test.名称}}"),
            Cell("{{t:ds_test.数量}}"));

        body.Append(new Table(row));
        main.Document = new Document(body);
        main.Document.Save();
    }

    private static TableCell Cell(string text) => new(new Paragraph(new Run(new Text(text))));

    [Fact]
    public void Replaces_inline_tags_and_expands_table_rows()
    {
        using var env = new TestEnv();
        var template = env.PathOf("template.docx");
        WriteTemplate(template);

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string> { ["period"] = "2026Q1" }, warnings);

        Assert.Empty(warnings);
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        var body = document.MainDocumentPart!.Document.Body!;
        var text = string.Concat(body.Descendants<Text>().Select(t => t.Text));

        Assert.Contains("合计 3 条", text);
        Assert.Contains("统计周期：2026Q1", text);
        Assert.DoesNotContain("{{", text);

        var rows = body.Descendants<TableRow>().ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal("1A1", RowText(rows[0]));
        Assert.Equal("3C3", RowText(rows[2]));
        Assert.All(rows, r => Assert.NotNull(r.TableRowProperties?.GetFirstChild<CantSplit>()));
    }

    [Fact]
    public void Draft_template_table_keeps_formatted_metric_tags_inside_one_cell_and_renders()
    {
        using var env = new TestEnv();
        var markdown = """
            # 指标表

            | 指标 | 数值 |
            | --- | --- |
            | 记录数 | {{m:m_count|#,##0}} |
            | 数量合计 | {{m:m_qty|#,##0}} |
            """;
        var template = env.PathOf("draft-table.docx");
        File.WriteAllBytes(template, DocxDraftBuilder.Build("指标表", markdown));

        using (var draft = WordprocessingDocument.Open(template, false))
        {
            var table = draft.MainDocumentPart!.Document.Body!.Descendants<Table>().Single();
            var rows = table.Elements<TableRow>().ToList();
            Assert.Equal(3, rows.Count);
            Assert.All(rows, row => Assert.Equal(2, row.Elements<TableCell>().Count()));
            Assert.Equal("{{m:m_count|#,##0}}", rows[1].Elements<TableCell>().Last().InnerText);
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, null, warnings);

        Assert.Empty(warnings);
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        var body = document.MainDocumentPart!.Document.Body!;
        var text = string.Concat(body.Descendants<Text>().Select(t => t.Text));
        Assert.DoesNotContain("{{", text);
        var rendered = body.Descendants<Table>().Single().Elements<TableRow>().ToList();
        Assert.Equal(2, rendered[1].Elements<TableCell>().Count());
        Assert.Contains("3", rendered[1].Elements<TableCell>().Last().InnerText);
        Assert.Contains("6", rendered[2].Elements<TableCell>().Last().InnerText);
    }

    [Fact]
    public void A_template_row_with_a_fixed_height_grows_for_data_rows()
    {
        using var env = new TestEnv();
        var template = env.PathOf("fixed-height.docx");

        // The template author pinned the row to 1 cm with hRule="exact".
        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var body = new Body();
            var row = new TableRow(
                new TableRowProperties(new TableRowHeight { Val = 567, HeightType = HeightRuleValues.Exact }),
                Cell("{{#t:ds_test}}{{t:ds_test.__index}}"),
                Cell("{{t:ds_test.名称}}"));
            body.Append(new Table(new TableProperties(), row));
            main.Document = new Document(body);
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, null, warnings);
        Assert.Empty(warnings);

        using var stream = new MemoryStream(bytes);
        using var rendered = WordprocessingDocument.Open(stream, false);
        var rows = rendered.MainDocumentPart!.Document.Body!.Descendants<TableRow>().ToList();
        Assert.Equal(3, rows.Count);

        // Data rows keep the minimum height but are allowed to grow.
        Assert.All(rows, row =>
        {
            var height = row.TableRowProperties?.GetFirstChild<TableRowHeight>();
            Assert.NotNull(height);
            Assert.Equal(HeightRuleValues.AtLeast, height!.HeightType!.Value);
            Assert.Equal(567u, height.Val!.Value);
        });
    }

    [Fact]
    public void Removes_the_template_row_when_every_data_row_is_hidden()
    {
        using var env = new TestEnv();
        var empty = env.PathOf("hidden.xlsx");
        using (var wb = new ClosedXML.Excel.XLWorkbook())
        {
            var ws = wb.AddWorksheet("空表");
            ws.Cell(1, 1).Value = "名称";
            ws.Cell(2, 1).Value = "隐藏";
            ws.Cell(3, 1).Value = "隐藏";
            ws.Row(2).Hide();
            ws.Row(3).Hide();
            wb.SaveAs(empty);
        }
        env.Store.DataSources.Add(new DataSourceDefinition
        {
            Id = "ds_empty",
            Name = "空数据",
            FilePath = "hidden.xlsx",
            Sheet = "空表",
            HeaderRow = 1,
            SkipHiddenRows = true
        });

        var template = env.PathOf("empty.docx");
        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(new Table(new TableRow(
                Cell("{{#t:ds_empty}}"),
                Cell("{{t:ds_empty.名称}}")))));
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        Assert.Empty(result.MainDocumentPart!.Document.Body!.Descendants<TableRow>());
        Assert.Contains(warnings, w => w.Contains("没有数据"));
    }

    [Fact]
    public void Warns_when_a_series_metric_is_used_inline()
    {
        using var env = new TestEnv();
        var template = env.PathOf("series.docx");

        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(new Paragraph(new Run(new Text("{{m:m_by_cat}}")))));
            main.Document.Save();
        }

        var warnings = new List<string>();
        Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        Assert.Contains(warnings, w => w.Contains("序列度量"));
    }

    [Fact]
    public void Warns_when_a_parameter_is_missing()
    {
        using var env = new TestEnv();
        var template = env.PathOf("param.docx");

        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(new Paragraph(new Run(new Text("{{p:period}}")))));
            main.Document.Save();
        }

        var warnings = new List<string>();
        Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        Assert.Contains(warnings, w => w.Contains("模板参数未提供"));
    }

    private static string RowText(TableRow row) => string.Concat(row.Descendants<Text>().Select(t => t.Text));

    [Fact]
    public void Renders_a_saved_table_definition()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_cat",
            Name = "类别汇总",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            Columns =
            {
                new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" },
                new TableColumn { Name = "数量合计", Kind = "agg", Agg = "sum", Field = "数量" },
                new TableColumn { Name = "均值", Kind = "expression", Expression = "[数量合计] / [送检数]" }
            },
            OrderBy = "送检数",
            Descending = true
        });

        var template = env.PathOf("table.docx");
        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var row = new TableRow(
                Cell("{{#t:tbl_cat}}{{t:tbl_cat.类别}}"),
                Cell("{{t:类别汇总.送检数}}"),   // id or name both resolve
                Cell("{{t:tbl_cat.均值|0.00}}"));
            main.Document = new Document(new Body(new Table(row)));
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        Assert.Empty(warnings);
        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        var rows = result.MainDocumentPart!.Document.Body!.Descendants<TableRow>().ToList();

        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "甲", "2", "2.00" }, Cells(rows[0]));
        Assert.Equal(new[] { "乙", "1", "2.00" }, Cells(rows[1]));
    }

    [Fact]
    public void Warns_when_a_table_definition_fails()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_bad",
            Name = "坏表格",
            SourceId = TestEnv.SourceId,
            Columns = { new TableColumn { Name = "列", Kind = "field", Field = "没有这个字段" } }
        });

        var template = env.PathOf("bad.docx");
        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(new Table(new TableRow(
                Cell("{{#t:tbl_bad}}"),
                Cell("{{t:tbl_bad.列}}")))));
            main.Document.Save();
        }

        var warnings = new List<string>();
        Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        Assert.Contains(warnings, w => w.Contains("坏表格") && w.Contains("生成失败"));
    }

    private static string[] Cells(TableRow row) =>
        row.Elements<TableCell>().Select(c => string.Concat(c.Descendants<Text>().Select(t => t.Text))).ToArray();

    private static void AddCategoryTable(TestEnv env) =>
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_cat",
            Name = "类别汇总",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            Columns =
            {
                new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" },
                new TableColumn { Name = "数量合计", Kind = "agg", Agg = "sum", Field = "数量" },
                new TableColumn { Name = "均值", Kind = "expression", Expression = "[数量合计] / [送检数]" }
            },
            OrderBy = "送检数",
            Descending = true
        });

    [Fact]
    public void Paragraph_loops_expand_each_body_paragraph_per_data_row_and_clean_tags()
    {
        using var env = new TestEnv();
        AddCategoryTable(env);
        var template = env.PathOf("paragraph-loop.docx");
        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var body = new Body(
                new Paragraph(new Run(new Text("三、渠道表现"))),
                new Paragraph(new Run(new Text("{{#t:tbl_cat}}"))),
                new Paragraph(new Run(new Text("{{t:tbl_cat.类别}}：送检数 {{t:tbl_cat.送检数|#,##0}} 项，均值 {{t:tbl_cat.均值|0.00}} 元"))),
                new Paragraph(new Run(new Text("{{/t:tbl_cat}}"))),
                new Paragraph(new Run(new Text("合计 {{m:m_count}} 条"))));
            main.Document = new Document(body);
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        Assert.Empty(warnings);
        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        var paragraphs = result.MainDocumentPart!.Document.Body!.Elements<Paragraph>()
            .Select(p => string.Concat(p.Descendants<Text>().Select(t => t.Text))).ToList();
        Assert.Equal(new[]
        {
            "三、渠道表现",
            "甲：送检数 2 项，均值 2.00 元",
            "乙：送检数 1 项，均值 2.00 元",
            "合计 3 条"
        }, paragraphs);
        Assert.DoesNotContain("{{", string.Concat(paragraphs));
    }

    [Fact]
    public void Empty_paragraph_loop_is_removed_without_leaving_tags()
    {
        using var env = new TestEnv();
        var empty = env.PathOf("hidden-loop.xlsx");
        using (var wb = new ClosedXML.Excel.XLWorkbook())
        {
            var ws = wb.AddWorksheet("空表");
            ws.Cell(1, 1).Value = "名称";
            ws.Cell(2, 1).Value = "隐藏";
            ws.Row(2).Hide();
            wb.SaveAs(empty);
        }
        env.Store.DataSources.Add(new DataSourceDefinition
        {
            Id = "ds_empty_loop",
            Name = "空数据",
            FilePath = "hidden-loop.xlsx",
            Sheet = "空表",
            HeaderRow = 1,
            SkipHiddenRows = true
        });

        var template = env.PathOf("empty-loop.docx");
        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new Run(new Text("开始"))),
                new Paragraph(new Run(new Text("{{#t:ds_empty_loop}}"))),
                new Paragraph(new Run(new Text("{{t:ds_empty_loop.名称}}"))),
                new Paragraph(new Run(new Text("{{/t:ds_empty_loop}}"))),
                new Paragraph(new Run(new Text("结束")))));
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        var paragraphs = result.MainDocumentPart!.Document.Body!.Elements<Paragraph>()
            .Select(p => string.Concat(p.Descendants<Text>().Select(t => t.Text))).ToList();
        Assert.Equal(new[] { "开始", "结束" }, paragraphs);
        Assert.Contains(warnings, warning => warning.Contains("没有数据"));
    }

    [Fact]
    public void Markdown_pipe_table_with_a_template_row_renders_a_word_table()
    {
        using var env = new TestEnv();
        AddCategoryTable(env);
        var markdown = """
            # 渠道表现

            | 渠道 | 送检数 |
            | --- | --- |
            | {{#t:tbl_cat}}{{t:tbl_cat.类别}} | {{t:tbl_cat.送检数|#,##0}} |
            """;
        var template = env.PathOf("draft-loop-table.docx");
        File.WriteAllBytes(template, DocxDraftBuilder.Build("渠道表现", markdown));

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        Assert.Empty(warnings);
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        var body = document.MainDocumentPart!.Document.Body!;
        var text = string.Concat(body.Descendants<Text>().Select(t => t.Text));
        Assert.DoesNotContain("{{", text);
        var rows = body.Descendants<TableRow>().ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { "渠道", "送检数" }, Cells(rows[0]));
        Assert.Equal(new[] { "甲", "2" }, Cells(rows[1]));
        Assert.Equal(new[] { "乙", "1" }, Cells(rows[2]));
    }

    [Fact]
    public void Conditional_metric_tags_render_a_sign_prefix()
    {
        using var env = new TestEnv();
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_negative", Name = "负数", Expression = "[m_count] * -1"
        });

        var template = env.PathOf("conditional.docx");
        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new Run(new Text("{{m:m_count|>0:增加|<0:减少|0.00}}"))),
                new Paragraph(new Run(new Text("{{m:m_negative|>0:增加|<0:减少|0.00}}")))));
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        var text = string.Concat(result.MainDocumentPart!.Document.Body!.Descendants<Text>().Select(t => t.Text));

        Assert.Contains("增加3.00", text);
        Assert.Contains("减少3.00", text);
    }
}
