using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Tables;

namespace ReportStudio.Data;

/// <summary>
/// Exports a <see cref="TableData"/> as a real .xlsx workbook (typed cells, column formats) or
/// as CSV (UTF-8 with BOM so Excel detects Chinese, RFC 4180 quoting).
/// </summary>
public static class TableExporter
{
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string CsvContentType = "text/csv; charset=utf-8";

    /// <summary>Exports are built in memory; refuse absurdly large results instead of exhausting RAM.</summary>
    public const int MaxRows = 200_000;

    public static byte[] ToXlsx(TableData table, string? sheetName = null)
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add(WorksheetName(sheetName ?? table.Name));

        for (var c = 0; c < table.Columns.Count; c++)
        {
            var header = worksheet.Cell(1, c + 1);
            header.Value = table.Columns[c].Name;
            header.Style.Font.Bold = true;
            header.Style.Fill.BackgroundColor = XLColor.FromHtml("#F1F5F9");
        }

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var bold = r == table.SummaryRowIndex && table.SummaryRowBold;
            for (var c = 0; c < table.Columns.Count; c++)
            {
                var value = c < row.Length ? row[c] : null;
                var cell = worksheet.Cell(r + 2, c + 1);
                WriteCell(cell, value, table.Columns[c]);
                if (bold) cell.Style.Font.Bold = true;
            }
        }

        if (table.Columns.Count > 0)
        {
            worksheet.SheetView.FreezeRows(1);
            if (table.Rows.Count > 0) worksheet.RangeUsed()?.SetAutoFilter();
            worksheet.Columns(1, table.Columns.Count).AdjustToContents();
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public static byte[] ToCsv(TableData table)
    {
        var text = new StringBuilder();
        text.Append(string.Join(",", table.Columns.Select(column => CsvField(column.Name)))).Append("\r\n");

        foreach (var row in table.Rows)
        {
            for (var c = 0; c < table.Columns.Count; c++)
            {
                if (c > 0) text.Append(',');
                var value = c < row.Length ? row[c] : null;
                text.Append(CsvField(TableFormatting.FormatCell(table, c, value)));
            }
            text.Append("\r\n");
        }

        // BOM: Excel on Windows needs it to read UTF-8 Chinese correctly. GetBytes never emits
        // the preamble, so prepend it explicitly.
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var preamble = encoding.GetPreamble();
        var body = encoding.GetBytes(text.ToString());
        var bytes = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);
        return bytes;
    }

    private static void WriteCell(IXLCell cell, object? value, ColumnInfo column)
    {
        var excelFormat = ValueFormatter.ToExcelFormatCode(column.Format);

        switch (value)
        {
            case null or DBNull:
                return;

            case DateTime date:
                cell.Value = date;
                cell.Style.DateFormat.Format = excelFormat != "General"
                    ? excelFormat
                    : date.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm";
                return;

            case DateOnly dateOnly:
                cell.Value = dateOnly.ToDateTime(TimeOnly.MinValue);
                cell.Style.DateFormat.Format = excelFormat != "General" ? excelFormat : "yyyy-MM-dd";
                return;

            case bool flag:
                cell.Value = flag ? "是" : "否";
                return;

            case double or float or int or long or decimal or short or byte:
                cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (excelFormat != "General") cell.Style.NumberFormat.Format = excelFormat;
                return;

            default:
                cell.Value = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                return;
        }
    }

    /// <summary>Exports a columnar result directly without first creating row object arrays.</summary>
    public static byte[] ToXlsx(ColumnarTable table, string? sheetName = null)
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add(WorksheetName(sheetName ?? table.Name));
        for (var c = 0; c < table.Columns.Count; c++)
        {
            var header = worksheet.Cell(1, c + 1);
            header.Value = table.Columns[c].Name;
            header.Style.Font.Bold = true;
            header.Style.Fill.BackgroundColor = XLColor.FromHtml("#F1F5F9");
        }

        var r = 0;
        foreach (var row in table.EnumerateRows())
        {
            var bold = r == table.SummaryRowIndex && table.SummaryRowBold;
            for (var c = 0; c < table.Columns.Count; c++)
            {
                var value = c < row.Length ? row[c] : null;
                var cell = worksheet.Cell(r + 2, c + 1);
                WriteCell(cell, value, table.Columns[c]);
                if (bold) cell.Style.Font.Bold = true;
            }
            r++;
        }

        if (table.Columns.Count > 0)
        {
            worksheet.SheetView.FreezeRows(1);
            if (r > 0) worksheet.RangeUsed()?.SetAutoFilter();
            worksheet.Columns(1, table.Columns.Count).AdjustToContents();
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public static byte[] ToCsv(ColumnarTable table)
    {
        var text = new StringBuilder();
        text.Append(string.Join(",", table.Columns.Select(column => CsvField(column.Name)))).Append("\r\n");
        foreach (var row in table.EnumerateRows())
        {
            for (var c = 0; c < table.Columns.Count; c++)
            {
                if (c > 0) text.Append(',');
                var value = c < row.Length ? row[c] : null;
                text.Append(CsvField(TableFormatting.FormatCell(table.Columns[c], value)));
            }
            text.Append("\r\n");
        }
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var preamble = encoding.GetPreamble();
        var body = encoding.GetBytes(text.ToString());
        var bytes = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);
        return bytes;
    }

    private static string CsvField(string? value)
    {
        var text = value ?? "";
        if (text.Length == 0) return "";
        var needsQuotes = text.Contains(',') || text.Contains('"') ||
                          text.Contains('\n') || text.Contains('\r');
        return needsQuotes ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }

    private static string WorksheetName(string? name)
    {
        var text = string.IsNullOrWhiteSpace(name) ? "数据" : name.Trim();
        foreach (var ch in new[] { ':', '\\', '/', '?', '*', '[', ']' })
            text = text.Replace(ch, '_');
        return text.Length > 31 ? text[..31] : text;
    }
}
