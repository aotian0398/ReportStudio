using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Storage;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public class TableFormatTests
{
    private static TableEngine Engine(TestEnv env) => new(env.Store, new XlsxService(env.Files));

    private static TableDefinition QtyTable() => new()
    {
        Id = "tbl_fmt",
        Name = "格式表",
        SourceId = TestEnv.SourceId,
        Columns = { new TableColumn { Name = "数量", Kind = "field", Field = "数量" } }
    };

    // ------------------------------------------------------------ formatting

    [Fact]
    public void Formats_numbers_dates_and_text_for_every_output()
    {
        var table = new TableData { Name = "格式" };
        table.Columns.Add(new ColumnInfo { Name = "数", Type = "Number", Format = "0.##" });
        table.Columns.Add(new ColumnInfo { Name = "日期", Type = "Date" });
        table.Columns.Add(new ColumnInfo { Name = "文本", Type = "Text" });

        Assert.Equal("1234.5", TableFormatting.FormatCell(table, 0, 1234.5d));
        Assert.Equal("2026-11-23", TableFormatting.FormatCell(table, 1, new DateTime(2026, 11, 23)));
        Assert.Equal("甲站", TableFormatting.FormatCell(table, 2, "甲站"));
        Assert.Equal("", TableFormatting.FormatCell(table, 0, null));
    }

    [Fact]
    public void Inline_tag_format_wins_over_the_column_format()
    {
        var table = new TableData { Name = "格式" };
        table.Columns.Add(new ColumnInfo { Name = "数", Type = "Number", Format = "0.##" });

        Assert.Equal("1,235", TableFormatting.FormatCell(table, 0, 1234.5d, "#,##0"));
        Assert.Equal("1,234.50", TableFormatting.FormatCell(table, 0, 1234.5d, "#,##0.00"));
    }

    // ------------------------------------------------------------ engine wiring

    [Fact]
    public void Table_level_number_format_fills_numeric_columns_without_their_own_format()
    {
        using var env = new TestEnv();
        var definition = QtyTable();
        definition.NumberFormat = "0.00";

        using var db = new DuckDbSession();
        var table = Engine(env).Build(definition, db, null);

        Assert.Equal("0.00", Assert.Single(table.Columns, c => c.Name == "数量").Format);
    }

    [Fact]
    public void Column_format_wins_over_the_table_level_default()
    {
        using var env = new TestEnv();
        var definition = QtyTable();
        definition.NumberFormat = "0.00";
        definition.Columns[0].Format = "#,##0";

        using var db = new DuckDbSession();
        var table = Engine(env).Build(definition, db, null);

        Assert.Equal("#,##0", Assert.Single(table.Columns, c => c.Name == "数量").Format);
    }

    [Fact]
    public void Formats_survive_a_store_reload()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_fmt_saved",
            Name = "格式持久化",
            SourceId = TestEnv.SourceId,
            NumberFormat = "0.00",
            Columns = { new TableColumn { Name = "数量", Kind = "field", Field = "数量", Format = "0" } }
        });
        env.Store.SaveAll();

        var reloaded = new ReportStore(env.Paths);
        var table = Assert.Single(reloaded.Tables, t => t.Id == "tbl_fmt_saved");

        Assert.Equal("0.00", table.NumberFormat);
        Assert.Equal("0", table.Columns[0].Format);
    }

    // ------------------------------------------------------------ DOCX / HTML

    private static DocxRenderer Docx(TestEnv env)
    {
        var xlsx = new XlsxService(env.Files);
        return new DocxRenderer(env.Store, xlsx, new MetricEngine(env.Store, xlsx), new TableEngine(env.Store, xlsx));
    }

    private static TableCell Cell(string text) =>
        new(new Paragraph(new Run(new Text(text))));

    [Fact]
    public void Docx_table_uses_the_column_format()
    {
        using var env = new TestEnv();
        var definition = QtyTable();
        definition.Columns[0].Format = "0.00";
        env.Store.Tables.Add(definition);

        var template = env.PathOf("format.docx");
        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(new DocumentFormat.OpenXml.Wordprocessing.Table(
                new TableRow(Cell("{{#t:tbl_fmt}}{{t:tbl_fmt.数量}}")))));
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Docx(env).Render(template, new Dictionary<string, string>(), warnings);
        Assert.Empty(warnings);

        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        var text = string.Concat(result.MainDocumentPart!.Document.Body!
            .Descendants<Text>().Select(t => t.Text));
        Assert.Equal("1.002.003.00", text);
    }

    [Fact]
    public void Html_table_uses_the_table_level_format()
    {
        using var env = new TestEnv();
        var definition = QtyTable();
        definition.NumberFormat = "0.00";
        env.Store.Tables.Add(definition);

        var xlsx = new XlsxService(env.Files);
        var renderer = new HtmlTemplateRenderer(new MetricEngine(env.Store, xlsx), new TableEngine(env.Store, xlsx));
        var html = renderer.Render("{{table.tbl_fmt}}",
            id => env.Store.Metrics.FirstOrDefault(m => m.Id == id),
            id => env.Store.Tables.FirstOrDefault(t => t.Id == id),
            null, new List<string>());

        Assert.Contains("<td>1.00</td>", html);
    }
}

