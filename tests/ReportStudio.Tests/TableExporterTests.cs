using System.Text;
using ClosedXML.Excel;
using ReportStudio.Data;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>Preview exports: .xlsx keeps typed cells, .csv is UTF-8 (BOM) with RFC 4180 quoting.</summary>
public sealed class TableExporterTests
{
    private static TableData SampleTable(bool withNewline = false)
    {
        var table = new TableData { Name = "导出测试" };
        table.Columns.Add(new ColumnInfo { Name = "名称", Type = "Text" });
        table.Columns.Add(new ColumnInfo { Name = "数量", Type = "Number", Format = "#,##0.00" });
        table.Columns.Add(new ColumnInfo { Name = "日期", Type = "Date", Format = "yyyy-MM-dd" });
        table.Columns.Add(new ColumnInfo { Name = "标记", Type = "Bool" });

        table.Rows.Add(new object?[] { "A,1", 2d, new DateTime(2026, 1, 5), true });
        table.Rows.Add(new object?[]
        {
            withNewline ? "引号\"与\n换行" : "引号\"与逗号",
            3d,
            new DateTime(2026, 2, 6),
            false
        });
        return table;
    }

    [Fact]
    public void Xlsx_keeps_typed_cells_and_column_formats()
    {
        var bytes = TableExporter.ToXlsx(SampleTable(), "数据");

        Assert.Equal((byte)'P', bytes[0]);   // xlsx is a zip container

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheet(1);
        Assert.Equal("名称", sheet.Cell(1, 1).GetString());
        Assert.Equal("数量", sheet.Cell(1, 2).GetString());

        Assert.Equal(2d, sheet.Cell(2, 2).GetDouble());
        Assert.Equal("#,##0.00", sheet.Cell(2, 2).Style.NumberFormat.Format);
        Assert.Equal(new DateTime(2026, 1, 5), sheet.Cell(2, 3).GetDateTime());
        Assert.Equal("yyyy-MM-dd", sheet.Cell(2, 3).Style.DateFormat.Format);

        Assert.Equal("是", sheet.Cell(2, 4).GetString());
        Assert.Equal("否", sheet.Cell(3, 4).GetString());
        Assert.Equal(3, sheet.LastRowUsed()!.RowNumber());
    }

    [Fact]
    public void Xlsx_renders_the_summary_row_bold()
    {
        var table = SampleTable();
        table.Rows.Add(new object?[] { "合计", 5d, new DateTime(2026, 1, 7), null });
        table.SummaryRowIndex = 2;
        table.SummaryRowBold = true;

        var bytes = TableExporter.ToXlsx(table);

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheet(1);
        Assert.True(sheet.Cell(4, 1).Style.Font.Bold);      // header is row 1, summary is row 4
        Assert.False(sheet.Cell(2, 1).Style.Font.Bold);
    }

    [Fact]
    public void Csv_starts_with_bom_and_quotes_special_fields()
    {
        var bytes = TableExporter.ToCsv(SampleTable(withNewline: true));

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());   // BOM for Excel

        var text = Encoding.UTF8.GetString(bytes);
        Assert.StartsWith("\uFEFF名称,数量,日期,标记", text);
        Assert.Contains("\"A,1\"", text);                     // comma quoted
        Assert.Contains("2.00", text);                        // column format applied
        Assert.Contains("\"引号\"\"与", text);                // quote escaped
        Assert.Contains("换行\"", text);                      // newline stays inside the quoted field
        Assert.Contains("2026-02-06", text);
    }

    [Fact]
    public void Csv_writes_one_line_per_row_when_no_newlines()
    {
        var text = Encoding.UTF8.GetString(TableExporter.ToCsv(SampleTable()));

        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
    }

    [Fact]
    public void Columnar_export_formats_values_and_keeps_summary_bold()
    {
        var table = SampleTable();
        table.Rows.Add(new object?[] { "合计", 5d, new DateTime(2026, 1, 7), null });
        table.SummaryRowIndex = 2;
        table.SummaryRowBold = true;
        var columnar = ColumnarTable.FromTableData(table);

        var bytes = TableExporter.ToXlsx(columnar, "列式导出");
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheet(1);
        Assert.Equal("名称", sheet.Cell(1, 1).GetString());
        Assert.Equal(2d, sheet.Cell(2, 2).GetDouble());
        Assert.Equal("#,##0.00", sheet.Cell(2, 2).Style.NumberFormat.Format);
        Assert.True(sheet.Cell(4, 1).Style.Font.Bold);
        Assert.False(sheet.Cell(2, 1).Style.Font.Bold);

        var csv = TableExporter.ToCsv(columnar);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, csv.Take(3).ToArray());
        var text = Encoding.UTF8.GetString(csv);
        Assert.StartsWith("\uFEFF名称,数量,日期,标记", text);
        Assert.Contains("2.00", text);
        Assert.Contains("2026-02-06", text);
        Assert.Contains("合计,5.00,2026-01-07,", text);
    }

    [Fact]
    public void Worksheet_name_is_sanitised_and_shortened()
    {
        var bytes = TableExporter.ToXlsx(SampleTable(), "2026/10: 汇总 [草稿] 这个名称明显超过了三十一个字符的限制");

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var name = workbook.Worksheet(1).Name;
        Assert.True(name.Length <= 31);
        Assert.DoesNotContain("/", name);
        Assert.DoesNotContain(":", name);
    }

    [Fact]
    public void Empty_table_still_produces_a_header_only_file()
    {
        var table = new TableData { Name = "空" };
        table.Columns.Add(new ColumnInfo { Name = "列", Type = "Text" });

        var xlsx = TableExporter.ToXlsx(table);
        using (var workbook = new XLWorkbook(new MemoryStream(xlsx)))
        {
            Assert.Equal("列", workbook.Worksheet(1).Cell(1, 1).GetString());
        }

        var csv = Encoding.UTF8.GetString(TableExporter.ToCsv(table));
        Assert.Equal("\uFEFF列\r\n", csv);
    }
}
