using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Tables;

namespace ReportStudio.Rendering;

/// <summary>
/// Renders .html templates: <c>{{params.x}}</c>, <c>{{metric.id}}</c> and <c>{{table.id}}</c>.
/// Also builds the simple HTML summary used when a non-HTML template asks for HTML output.
/// </summary>
public sealed class HtmlTemplateRenderer
{
    private static readonly Regex MetricTag = new(@"\{\{metric\.([A-Za-z0-9_-]+)\}\}", RegexOptions.Compiled);
    private static readonly Regex TableTag = new(@"\{\{table\.([A-Za-z0-9_-]+)\}\}", RegexOptions.Compiled);
    private static readonly Regex LayoutTag = new(@"\{\{layout\.([A-Za-z0-9_-]+)\}\}", RegexOptions.Compiled);

    private readonly MetricEngine _metrics;
    private readonly TableEngine _tables;
    private readonly ReportStore? _store;

    public HtmlTemplateRenderer(MetricEngine metrics, TableEngine tables, ReportStore? store = null)
    {
        _metrics = metrics;
        _tables = tables;
        _store = store;
    }

    public string RenderFile(string templatePath,
        Func<string, MetricDefinition?> findMetric,
        Func<string, TableDefinition?> findTable,
        IReadOnlyDictionary<string, string>? parameters,
        List<string> warnings,
        RenderTrace? trace = null) =>
        Render(File.ReadAllText(templatePath), findMetric, findTable, parameters, warnings, trace);

    public string Render(string templateContent,
        Func<string, MetricDefinition?> findMetric,
        Func<string, TableDefinition?> findTable,
        IReadOnlyDictionary<string, string>? parameters,
        List<string> warnings,
        RenderTrace? trace = null)
    {
        var html = templateContent;

        if (parameters is not null)
        {
            foreach (var (key, value) in parameters)
            {
                html = html.Replace("{{params." + key + "}}", value ?? "");
                html = html.Replace("{{" + key + "}}", value ?? "");
            }
        }

        foreach (Match match in MetricTag.Matches(html).DistinctBy(m => m.Value))
        {
            var id = match.Groups[1].Value;
            var metric = findMetric(id);
            if (metric is null)
            {
                warnings.Add($"HTML模板中的度量不存在：{id}");
                html = html.Replace(match.Value, $"[缺失度量:{id}]");
                continue;
            }

            try
            {
                using var db = new DuckDbSession();
                var result = _metrics.EvaluateDefinition(metric, db, parameters);
                trace?.Metric(result);
                var replacement = result.IsSeries ? (result.Display ?? "[序列]") : (result.Display ?? result.Value?.ToString() ?? "");
                html = html.Replace(match.Value, WebUtility.HtmlEncode(replacement));
            }
            catch (Exception ex)
            {
                warnings.Add($"度量 {id} 计算失败：{ex.Message}");
                html = html.Replace(match.Value, $"[错误:{id}]");
            }
        }

        foreach (Match match in TableTag.Matches(html).DistinctBy(m => m.Value))
        {
            var id = match.Groups[1].Value;
            var table = findTable(id);
            if (table is null)
            {
                warnings.Add($"HTML模板中的表格不存在：{id}");
                html = html.Replace(match.Value, $"[缺失表格:{id}]");
                continue;
            }

            try
            {
                using var db = new DuckDbSession();
                var data = _tables.BuildColumnar(table, db, parameters);
                trace?.Table(table.Id, data);
                html = html.Replace(match.Value, BuildTableHtml(data));
            }
            catch (Exception ex)
            {
                warnings.Add($"表格 {id} 构建失败：{ex.Message}");
                html = html.Replace(match.Value, $"[错误表格:{id}]");
            }
        }

        foreach (Match match in LayoutTag.Matches(html).DistinctBy(m => m.Value))
        {
            var id = match.Groups[1].Value;
            var layout = _store?.TableLayouts.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, id, StringComparison.OrdinalIgnoreCase));
            if (layout is null)
            {
                warnings.Add($"HTML模板中的表格布局不存在：{id}");
                html = html.Replace(match.Value, $"[缺失表格布局:{id}]");
                continue;
            }
            var tableDefinition = _store!.Tables.FirstOrDefault(item =>
                string.Equals(item.Id, layout.TableId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, layout.TableId, StringComparison.OrdinalIgnoreCase));
            if (tableDefinition is null)
            {
                warnings.Add($"表格布局 {id} 绑定的数据表格不存在：{layout.TableId}");
                html = html.Replace(match.Value, $"[错误布局:{id}]");
                continue;
            }
            try
            {
                using var db = new DuckDbSession();
                var data = _tables.BuildColumnar(tableDefinition, db, parameters);
                var dataRows = data.EnumerateRows().ToList();
                var fullData = dataRows.Where((_, index) => index != data.SummaryRowIndex).ToList();
                var resolved = new ReportTableLayoutEngine().Resolve(layout, data, dataRows, data.SummaryRowIndex, fullData);
                html = html.Replace(match.Value, ReportTableHtmlRenderer.Render(resolved));
            }
            catch (Exception ex)
            {
                warnings.Add($"表格布局 {id} 构建失败：{ex.Message}");
                html = html.Replace(match.Value, $"[错误布局:{id}]");
            }
        }

        warnings.Add("HTML模板：已支持 {{params.*}}、{{metric.<id>}}、{{table.<id>}}（简单表格）、{{layout.<id>}}（表格布局）。");
        return html;
    }

    private static string BuildTableHtml(TabularTable data)
    {
        var sb = new StringBuilder();
        sb.Append("<table border=\"1\" cellpadding=\"4\" cellspacing=\"0\" style=\"border-collapse:collapse;width:100%;\">");
        sb.Append("<thead><tr>");
        foreach (var column in data.Columns)
            sb.Append("<th>").Append(WebUtility.HtmlEncode(column.Name)).Append("</th>");
        sb.Append("</tr></thead><tbody>");
        var r = 0;
        foreach (var row in data.EnumerateRows())
        {
            var isSummary = r == data.SummaryRowIndex;
            sb.Append(isSummary && data.SummaryRowBold
                ? "<tr style=\"font-weight:600;background:#f5f5f5;\">"
                : "<tr>");
            for (var c = 0; c < row.Length; c++)
                sb.Append("<td>").Append(WebUtility.HtmlEncode(TableFormatting.FormatCell(data.Columns[c], row[c]))).Append("</td>");
            sb.Append("</tr>");
            r++;
        }
        sb.Append("</tbody></table>");
        return sb.ToString();
    }

    /// <summary>Fallback page for DOCX/PDF jobs that also request HTML.</summary>
    public static string BuildSummary(string templateName, IReadOnlyDictionary<string, string>? parameters, IEnumerable<string> warnings)
    {
        var list = warnings.Distinct().ToList();
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"zh-CN\"><head><meta charset=\"utf-8\"/>");
        sb.AppendLine($"<title>{WebUtility.HtmlEncode(templateName)}</title>");
        sb.AppendLine("<style>body{font-family:Segoe UI,Arial,sans-serif;max-width:900px;margin:24px auto;padding:0 16px;color:#222;}h1{font-size:1.4rem;} .meta{color:#555;font-size:0.9rem;} pre{background:#f5f5f5;padding:12px;border-radius:4px;overflow:auto;white-space:pre-wrap;}</style>");
        sb.AppendLine("</head><body>");
        sb.AppendLine($"<h1>报告：{WebUtility.HtmlEncode(templateName)}</h1>");
        sb.AppendLine($"<p class=\"meta\">生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}</p>");
        sb.AppendLine("<h2>参数</h2>");
        sb.AppendLine("<pre>" + WebUtility.HtmlEncode(JsonSerializer.Serialize(parameters ?? new Dictionary<string, string>(), new JsonSerializerOptions { WriteIndented = true })) + "</pre>");
        if (list.Count > 0)
        {
            sb.AppendLine("<h2>警告</h2><ul>");
            foreach (var warning in list) sb.AppendLine($"<li>{WebUtility.HtmlEncode(warning)}</li>");
            sb.AppendLine("</ul>");
        }
        else sb.AppendLine("<p>无警告。</p>");
        sb.AppendLine("<hr/><p class=\"meta\">由 ReportStudio 生成（HTML 阶段1摘要）。</p>");
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }
}
