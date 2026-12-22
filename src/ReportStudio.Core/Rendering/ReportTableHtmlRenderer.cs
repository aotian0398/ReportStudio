using System.Net;
using System.Text;
using ReportStudio.Models;

namespace ReportStudio.Rendering;

/// <summary>Renders a resolved <see cref="TableLayoutResolved"/> grid as an HTML table.</summary>
public static class ReportTableHtmlRenderer
{
    public static string Render(TableLayoutResolved layout)
    {
        if (layout is null || layout.Columns.Count == 0) return "";
        var sb = new StringBuilder();
        sb.Append("<div class=\"layout-table-wrap\"><table class=\"layout-table\">");
        sb.Append("<colgroup>");
        foreach (var column in layout.Columns)
            sb.Append("<col style=\"width:").Append(column.Width.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("px\" />");
        sb.Append("</colgroup><tbody>");
        foreach (var row in layout.Rows)
        {
            sb.Append("<tr class=\"layout-row-").Append(WebUtility.HtmlEncode(row.Kind)).Append('"');
            if (row.Height is > 0)
                sb.Append(" style=\"height:").Append(row.Height.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)).Append("px\"");
            sb.Append('>');
            foreach (var cell in row.Cells)
            {
                sb.Append("<td");
                if (cell.ColSpan > 1) sb.Append(" colspan=\"").Append(cell.ColSpan).Append('"');
                if (cell.RowSpan > 1) sb.Append(" rowspan=\"").Append(cell.RowSpan).Append('"');
                var styles = new List<string>();
                if (!string.IsNullOrWhiteSpace(cell.Align)) styles.Add("text-align:" + cell.Align);
                if (!string.IsNullOrWhiteSpace(cell.VerticalAlign)) styles.Add("vertical-align:" + cell.VerticalAlign);
                if (cell.Bold) styles.Add("font-weight:600");
                if (cell.Italic) styles.Add("font-style:italic");
                if (cell.FontSize is > 0) styles.Add("font-size:" + cell.FontSize.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "px");
                if (!string.IsNullOrWhiteSpace(cell.Color)) styles.Add("color:" + cell.Color);
                if (!string.IsNullOrWhiteSpace(cell.BackgroundColor)) styles.Add("background-color:" + cell.BackgroundColor);
                if (styles.Count > 0) sb.Append(" style=\"").Append(string.Join(';', styles)).Append('"');
                sb.Append('>').Append(WebUtility.HtmlEncode(cell.Text ?? "")).Append("</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table></div>");
        return sb.ToString();
    }
}
