using System.Globalization;
using System.Net;
using System.Text;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Models;
using ReportStudio.Rendering;

namespace ReportStudio.Data;

/// <summary>Exports a resolved table layout grid to Excel, Word and standalone HTML.</summary>
public static class TableLayoutExporter
{
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string DocxContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    public static byte[] ToXlsx(TableLayoutResolved layout, string? sheetName = null)
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add(WorksheetName(sheetName ?? "表格布局"));
        for (var c = 0; c < layout.Columns.Count; c++)
            worksheet.Column(c + 1).Width = Math.Max(8, layout.Columns[c].Width / 7.0);

        for (var r = 0; r < layout.Rows.Count; r++)
        {
            var row = layout.Rows[r];
            if (row.Height is > 0) worksheet.Row(r + 1).Height = row.Height.Value * 0.75;
            foreach (var cell in row.Cells)
            {
                if (cell.Col >= layout.Columns.Count) continue;
                var col = Math.Clamp(cell.Col, 0, layout.Columns.Count - 1);
                var colSpan = Math.Clamp(cell.ColSpan, 1, layout.Columns.Count - col);
                var rowSpan = Math.Clamp(cell.RowSpan, 1, layout.Rows.Count - r);
                var target = worksheet.Cell(r + 1, col + 1);
                target.Value = cell.Text ?? "";
                if (colSpan > 1 || rowSpan > 1)
                {
                    var range = worksheet.Range(r + 1, col + 1, r + rowSpan, col + colSpan);
                    range.Merge();
                    target = range.FirstCell();
                }
                ApplyXlsxStyle(target.Style, cell, row.Kind);
                if (colSpan > 1 || rowSpan > 1)
                {
                    var range = worksheet.Range(r + 1, col + 1, r + rowSpan, col + colSpan);
                    range.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
                    range.Style.Border.TopBorder = XLBorderStyleValues.Thin;
                    range.Style.Border.LeftBorder = XLBorderStyleValues.Thin;
                    range.Style.Border.RightBorder = XLBorderStyleValues.Thin;
                }
            }
        }

        if (layout.Rows.Count > 0 && layout.Columns.Count > 0)
        {
            var headerCount = 0;
            while (headerCount < layout.Rows.Count && layout.Rows[headerCount].Kind == "header") headerCount++;
            if (headerCount > 0) worksheet.SheetView.FreezeRows(headerCount);
            worksheet.Range(1, 1, layout.Rows.Count, layout.Columns.Count).Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            worksheet.Range(1, 1, layout.Rows.Count, layout.Columns.Count).Style.Border.TopBorder = XLBorderStyleValues.Thin;
            worksheet.Range(1, 1, layout.Rows.Count, layout.Columns.Count).Style.Border.LeftBorder = XLBorderStyleValues.Thin;
            worksheet.Range(1, 1, layout.Rows.Count, layout.Columns.Count).Style.Border.RightBorder = XLBorderStyleValues.Thin;
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void ApplyXlsxStyle(IXLStyle style, TableLayoutResolvedCell cell, string rowKind)
    {
        style.Font.Bold = cell.Bold || rowKind is "header" or "subtotal" or "summary";
        style.Font.Italic = cell.Italic;
        if (cell.FontSize is > 0) style.Font.FontSize = cell.FontSize.Value;
        if (TryColor(cell.Color, out var font)) style.Font.FontColor = font;
        if (TryColor(cell.BackgroundColor, out var fill)) style.Fill.BackgroundColor = fill;
        else if (rowKind is "header" or "subtotal" or "summary") style.Fill.BackgroundColor = XLColor.FromHtml("#F1F5F9");
        style.Alignment.Horizontal = (cell.Align ?? "left").ToLowerInvariant() switch
        {
            "center" => XLAlignmentHorizontalValues.Center,
            "right" => XLAlignmentHorizontalValues.Right,
            _ => XLAlignmentHorizontalValues.Left
        };
        style.Alignment.Vertical = (cell.VerticalAlign ?? "middle").ToLowerInvariant() switch
        {
            "top" => XLAlignmentVerticalValues.Top,
            "bottom" => XLAlignmentVerticalValues.Bottom,
            _ => XLAlignmentVerticalValues.Center
        };
        style.Alignment.WrapText = true;
    }

    public static byte[] ToDocx(TableLayoutResolved layout, string? title = null)
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body());
            var body = main.Document.Body!;
            if (!string.IsNullOrWhiteSpace(title))
            {
                body.Append(new Paragraph(new ParagraphProperties(new Justification { Val = JustificationValues.Center }),
                    new Run(new RunProperties(new Bold(), new FontSize { Val = "32" }), new Text(title))));
            }
            if (layout.Columns.Count > 0 && layout.Rows.Count > 0)
                body.Append(BuildWordTable(layout));
            body.Append(new SectionProperties(
                new PageSize { Width = 16838U, Height = 11906U },
                new PageMargin { Top = 720, Bottom = 720, Left = 720, Right = 720, Header = 360, Footer = 360, Gutter = 0 }));
            main.Document.Save();
        }
        return stream.ToArray();
    }

    public static Table BuildWordTable(TableLayoutResolved layout)
    {
        var rows = layout.Rows;
        var colCount = layout.Columns.Count;
        var owners = new Dictionary<(int Row, int Col), (int Row, int Col, TableLayoutResolvedCell Cell)>();
        for (var r = 0; r < rows.Count; r++)
        {
            foreach (var cell in rows[r].Cells)
            {
                if (cell.Col < 0 || cell.Col >= colCount) continue;
                for (var rr = r; rr < Math.Min(rows.Count, r + Math.Max(1, cell.RowSpan)); rr++)
                {
                    for (var cc = cell.Col; cc < Math.Min(colCount, cell.Col + Math.Max(1, cell.ColSpan)); cc++)
                        owners[(rr, cc)] = (r, cell.Col, cell);
                }
            }
        }

        var table = new Table();
        var props = new TableProperties(
            new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" },
            new TableLayout { Type = TableLayoutValues.Fixed },
            new TableBorders(
                new TopBorder { Val = BorderValues.Single, Size = 4, Color = "D1D5DB" },
                new BottomBorder { Val = BorderValues.Single, Size = 4, Color = "D1D5DB" },
                new LeftBorder { Val = BorderValues.Single, Size = 4, Color = "D1D5DB" },
                new RightBorder { Val = BorderValues.Single, Size = 4, Color = "D1D5DB" },
                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "E5E7EB" },
                new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "E5E7EB" }));
        table.Append(props);
        var grid = new TableGrid();
        foreach (var column in layout.Columns)
            grid.Append(new GridColumn { Width = Math.Max(200, column.Width * 15).ToString(CultureInfo.InvariantCulture) });
        table.Append(grid);

        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var tr = new TableRow();
            var rowProps = new TableRowProperties();
            if (row.Height is > 0)
                rowProps.Append(new TableRowHeight { Val = (uint)Math.Round(row.Height.Value * 15), HeightType = HeightRuleValues.AtLeast });
            if (row.Kind == "header" && row.RepeatOnPage) rowProps.Append(new TableHeader());
            tr.Append(rowProps);
            var c = 0;
            while (c < colCount)
            {
                if (!owners.TryGetValue((r, c), out var owner))
                {
                    tr.Append(BuildWordCell(new TableLayoutResolvedCell(), row.Kind, null, 1));
                    c += 1;
                    continue;
                }
                if (owner.Row == r && owner.Col == c)
                {
                    var cell = owner.Cell;
                    var colSpan = Math.Clamp(cell.ColSpan, 1, colCount - c);
                    var rowSpan = Math.Clamp(cell.RowSpan, 1, rows.Count - r);
                    tr.Append(BuildWordCell(cell, row.Kind, rowSpan > 1 ? MergedCellValues.Restart : null, colSpan));
                    c += colSpan;
                    continue;
                }
                if (owner.Row < r && owner.Col == c)
                {
                    var cell = owner.Cell;
                    var colSpan = Math.Clamp(owner.Cell.ColSpan, 1, colCount - c);
                    tr.Append(BuildWordCell(cell, row.Kind, MergedCellValues.Continue, colSpan));
                    c += colSpan;
                    continue;
                }
                c += 1;
            }
            table.Append(tr);
        }
        return table;
    }

    private static TableCell BuildWordCell(TableLayoutResolvedCell cell, string rowKind,
        MergedCellValues? verticalMerge, int colSpan)
    {
        var tcPr = new TableCellProperties();
        if (colSpan > 1) tcPr.Append(new GridSpan { Val = colSpan });
        if (verticalMerge is not null)
            tcPr.Append(new VerticalMerge { Val = verticalMerge.Value });
        tcPr.Append(new TableCellVerticalAlignment
        {
            Val = (cell.VerticalAlign ?? "middle").ToLowerInvariant() switch
            {
                "top" => TableVerticalAlignmentValues.Top,
                "bottom" => TableVerticalAlignmentValues.Bottom,
                _ => TableVerticalAlignmentValues.Center
            }
        });
        var fillHex = Hex(cell.BackgroundColor)
            ?? (rowKind is "header" or "subtotal" or "summary" ? "F1F5F9" : null);
        if (fillHex is not null)
            tcPr.Append(new Shading { Val = ShadingPatternValues.Clear, Fill = fillHex });

        var tc = new TableCell(tcPr);
        var runProps = new RunProperties();
        if (cell.Bold || rowKind is "header" or "subtotal" or "summary") runProps.Append(new Bold());
        if (cell.Italic) runProps.Append(new Italic());
        var size = cell.FontSize is > 0 ? cell.FontSize.Value : 10.5;
        runProps.Append(new FontSize { Val = Math.Round(size * 2).ToString(CultureInfo.InvariantCulture) });
        if (Hex(cell.Color) is { } fontHex)
            runProps.Append(new Color { Val = fontHex });

        var paragraph = new Paragraph();
        var align = (cell.Align ?? "left").ToLowerInvariant();
        if (align is "center" or "right")
            paragraph.Append(new ParagraphProperties(new Justification
            {
                Val = align == "center" ? JustificationValues.Center : JustificationValues.Right
            }));
        var run = new Run(runProps);
        if (!string.IsNullOrEmpty(cell.Text))
            run.Append(new Text(cell.Text) { Space = SpaceProcessingModeValues.Preserve });
        paragraph.Append(run);
        tc.Append(paragraph);
        return tc;
    }

    public static byte[] ToHtml(TableLayoutResolved layout, string title)
    {
        var table = ReportTableHtmlRenderer.Render(layout);
        var encodedTitle = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(title) ? "表格布局" : title);
        var html = new StringBuilder();
        html.Append("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\" />");
        html.Append("<title>").Append(encodedTitle).Append("</title><style>");
        html.Append("body{margin:24px;font-family:'Microsoft YaHei','Segoe UI',sans-serif;color:#1f2937;background:#fff;}");
        html.Append("h1{font-size:20px;margin:0 0 16px;}");
        html.Append(".layout-table-wrap{overflow:auto;}");
        html.Append(".layout-table{width:100%;border-collapse:collapse;table-layout:fixed;font-size:12px;font-variant-numeric:tabular-nums;}");
        html.Append(".layout-table td{padding:5px 8px;border:1px solid #e5e7eb;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}");
        html.Append(".layout-table tr.layout-row-header td{background:#f8fafc;font-weight:600;}");
        html.Append(".layout-table tr.layout-row-subtotal td,.layout-table tr.layout-row-summary td{background:#f1f5f9;font-weight:600;}");
        html.Append(".layout-table tr.layout-row-footer td{color:#64748b;}");
        html.Append("</style></head><body><h1>").Append(encodedTitle).Append("</h1>");
        html.Append(table);
        html.Append("</body></html>");
        return Encoding.UTF8.GetBytes(html.ToString());
    }

    private static bool TryColor(string? value, out XLColor color)
    {
        color = XLColor.NoColor;
        var hex = Hex(value);
        if (hex is null) return false;
        color = XLColor.FromHtml("#" + hex);
        return true;
    }

    private static string? Hex(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.StartsWith('#')) text = text[1..];
        if (text.Length != 6) return null;
        foreach (var ch in text)
            if (!Uri.IsHexDigit(ch)) return null;
        return text.ToUpperInvariant();
    }

    private static string WorksheetName(string name)
    {
        var text = string.IsNullOrWhiteSpace(name) ? "表格布局" : name.Trim();
        foreach (var ch in new[] { ':', '\\', '/', '?', '*', '[', ']' })
            text = text.Replace(ch, '_');
        return text.Length > 31 ? text[..31] : text;
    }
}
