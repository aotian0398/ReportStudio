using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.Docx;

public sealed class TemplateScanner
{
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private readonly ReportStore _store;
    private readonly XlsxService _xlsx;

    public TemplateScanner(ReportStore store, XlsxService xlsx)
    {
        _store = store;
        _xlsx = xlsx;
    }

    public TemplateScanResult Scan(string path)
    {
        var result = new TemplateScanResult();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var document = WordprocessingDocument.Open(path, false);
        var main = document.MainDocumentPart;
        if (main is null) return result;

        var paragraphs = new List<(Paragraph Paragraph, string Location)>();
        if (main.Document.Body is not null)
            foreach (var p in main.Document.Body.Descendants<Paragraph>())
                paragraphs.Add((p, "正文"));
        foreach (var header in main.HeaderParts)
            if (header.Header is not null)
                foreach (var p in header.Header.Descendants<Paragraph>())
                    paragraphs.Add((p, "页眉"));
        foreach (var footer in main.FooterParts)
            if (footer.Footer is not null)
                foreach (var p in footer.Footer.Descendants<Paragraph>())
                    paragraphs.Add((p, "页脚"));

        foreach (var (paragraph, location) in paragraphs)
        {
            var text = TagText.Text(paragraph);
            foreach (System.Text.RegularExpressions.Match match in TagText.TagRegex.Matches(text))
            {
                var inner = match.Groups[1].Value.Trim();
                var (name, format) = TagText.SplitFormat(inner);
                var tag = new TemplateTag
                {
                    Raw = match.Value,
                    Name = name,
                    Format = format,
                    Location = $"{location}：{TagText.Snippet(text)}"
                };

                if (name.StartsWith("#t:", StringComparison.OrdinalIgnoreCase))
                {
                    tag.Kind = "table";
                    var ds = name[3..].Trim();
                    tag.Dataset = ds;
                    tag.Name = ds;
                    tag.Resolved = FindTable(ds) is not null || FindSource(ds) is not null;
                    if (!tag.Resolved) result.Warnings.Add($"表格引用的数据源或表格不存在：{ds}");
                    if (!result.Datasets.Contains(ds, StringComparer.OrdinalIgnoreCase)) result.Datasets.Add(ds);
                    AddDistinct(result.Tags, seen, tag);
                    continue;
                }

                if (name.StartsWith("/t:", StringComparison.OrdinalIgnoreCase))
                {
                    tag.Kind = "tableEnd";
                    var ds = name[3..].Trim();
                    tag.Dataset = ds;
                    tag.Name = ds;
                    tag.Resolved = FindTable(ds) is not null || FindSource(ds) is not null;
                    AddDistinct(result.Tags, seen, tag);
                    continue;
                }

                if (name.StartsWith("t:", StringComparison.OrdinalIgnoreCase))
                {
                    tag.Kind = "tableField";
                    var reference = name[2..].Trim();
                    var dot = reference.IndexOf('.');
                    if (dot <= 0) { result.Warnings.Add($"表格字段标签格式错误：{match.Value}"); continue; }
                    var ds = reference[..dot].Trim();
                    var field = reference[(dot + 1)..].Trim();
                    tag.Dataset = ds;
                    tag.Field = field;
                    tag.Name = reference;
                    if (!result.Datasets.Contains(ds, StringComparer.OrdinalIgnoreCase)) result.Datasets.Add(ds);
                    tag.Resolved = FieldExists(ds, field, result);
                    AddDistinct(result.Tags, seen, tag);
                    continue;
                }

                if (name.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
                {
                    tag.Kind = "metric";
                    var key = name[2..].Trim();
                    tag.Name = key;
                    tag.Resolved = _store.Metrics.Any(m =>
                        string.Equals(m.Id, key, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(m.Name, key, StringComparison.OrdinalIgnoreCase));
                    if (!tag.Resolved) result.Warnings.Add($"度量值不存在：{key}");
                    else if (!result.Metrics.Contains(key, StringComparer.OrdinalIgnoreCase)) result.Metrics.Add(key);
                    AddDistinct(result.Tags, seen, tag);
                    continue;
                }

                if (name.StartsWith("p:", StringComparison.OrdinalIgnoreCase))
                {
                    tag.Kind = "param";
                    var key = name[2..].Trim();
                    tag.Name = key;
                    tag.Resolved = true;
                    if (!result.Params.Contains(key, StringComparer.OrdinalIgnoreCase)) result.Params.Add(key);
                    AddDistinct(result.Tags, seen, tag);
                    continue;
                }

                if (name.Equals("now", StringComparison.OrdinalIgnoreCase))
                {
                    tag.Kind = "function";
                    tag.Resolved = true;
                    AddDistinct(result.Tags, seen, tag);
                    continue;
                }

                tag.Kind = "unknown";
                tag.Resolved = false;
                result.Warnings.Add($"未识别的标签：{match.Value}");
                AddDistinct(result.Tags, seen, tag);
            }
        }

        ScanCharts(main, result, seen);
        return result;
    }

    private bool FieldExists(string ds, string field, TemplateScanResult result)
    {
        if (field.Equals("__index", StringComparison.OrdinalIgnoreCase)) return true;

        var table = FindTable(ds);
        if (table is not null)
        {
            if (table.IsGrouped && string.Equals(table.GroupBy?.Trim(), field, StringComparison.OrdinalIgnoreCase)) return true;
            if (table.Columns.Any(c => string.Equals(c.Name?.Trim(), field, StringComparison.OrdinalIgnoreCase))) return true;
            result.Warnings.Add($"表格「{table.Name}」中不存在列：{field}");
            return false;
        }

        var source = FindSource(ds);
        if (source is null) return false;
        try
        {
            var data = _xlsx.Read(source);
            if (data.IndexOf(field) >= 0) return true;
            result.Warnings.Add($"数据源「{source.Name}」中不存在字段：{field}");
            return false;
        }
        catch (Exception ex)
        {
            result.Warnings.Add($"数据源「{source.Name}」读取失败：{ex.Message}");
            return false;
        }
    }

    private TableDefinition? FindTable(string key) =>
        _store.Tables.FirstOrDefault(t =>
            string.Equals(t.Id, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Name, key, StringComparison.OrdinalIgnoreCase));

    private DataSourceDefinition? FindSource(string key) =>
        _store.DataSources.FirstOrDefault(d =>
            string.Equals(d.Id, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(d.Name, key, StringComparison.OrdinalIgnoreCase));

    private void ScanCharts(MainDocumentPart main, TemplateScanResult result, HashSet<string> seen)
    {
        var charts = main.ChartParts.ToList();
        foreach (var header in main.HeaderParts) charts.AddRange(header.ChartParts);
        foreach (var footer in main.FooterParts) charts.AddRange(footer.ChartParts);

        var index = 0;
        foreach (var chartPart in charts.DistinctBy(p => p.Uri))
        {
            index++;
            var info = new ChartInfo { Part = chartPart.Uri.ToString() };
            try
            {
                using var stream = chartPart.GetStream(FileMode.Open, FileAccess.Read);
                var xml = XDocument.Load(stream);
                var root = xml.Root;
                if (root is null) continue;

                info.Title = root.Descendants(C + "title").Descendants(A + "t").FirstOrDefault()?.Value;
                if (!string.IsNullOrWhiteSpace(info.Title))
                {
                    foreach (System.Text.RegularExpressions.Match titleMatch in
                             System.Text.RegularExpressions.Regex.Matches(info.Title, @"\{\{\s*m:([^}|]+?)\s*(?:\|\s*([^}]+?))?\s*\}\}"))
                    {
                        var titleTag = new TemplateTag
                        {
                            Raw = titleMatch.Value,
                            Kind = "chart",
                            Name = titleMatch.Groups[1].Value.Trim(),
                            Format = titleMatch.Groups[2].Success ? titleMatch.Groups[2].Value.Trim() : null,
                            Location = $"图表 {index} 标题"
                        };
                        titleTag.Resolved = result.Metrics.Contains(titleTag.Name, StringComparer.OrdinalIgnoreCase) ||
                                            _store.Metrics.Any(m => string.Equals(m.Id, titleTag.Name, StringComparison.OrdinalIgnoreCase) ||
                                                                    string.Equals(m.Name, titleTag.Name, StringComparison.OrdinalIgnoreCase));
                        if (!titleTag.Resolved) result.Warnings.Add($"图表标题引用的度量值不存在：{titleTag.Name}");
                        else if (!result.Metrics.Contains(titleTag.Name, StringComparer.OrdinalIgnoreCase)) result.Metrics.Add(titleTag.Name);
                        AddDistinct(result.Tags, seen, titleTag);
                    }
                }
                info.Kind = root.Descendants()
                    .FirstOrDefault(e => e.Name.Namespace == C && e.Name.LocalName.EndsWith("Chart", StringComparison.Ordinal) && e.Name.LocalName != "chart")
                    ?.Name.LocalName;
                info.HasEmbeddedWorkbook = chartPart.Parts.Select(p => p.OpenXmlPart).OfType<EmbeddedPackagePart>().Any();

                foreach (var ser in root.Descendants(C + "ser"))
                {
                    var name = ser.Element(C + "tx")?.Descendants(C + "v").FirstOrDefault()?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    info.Series.Add(name);

                    var match = System.Text.RegularExpressions.Regex.Match(name, @"^\{\{\s*m:([^}|]+?)\s*(?:\|\s*([^}]+?))?\s*\}\}$");
                    if (!match.Success) continue;
                    var tag = new TemplateTag
                    {
                        Raw = name,
                        Kind = "chart",
                        Name = match.Groups[1].Value.Trim(),
                        Format = match.Groups[2].Success ? match.Groups[2].Value.Trim() : null,
                        Location = $"图表 {index} 系列"
                    };
                    tag.Resolved = result.Metrics.Contains(tag.Name, StringComparer.OrdinalIgnoreCase) ||
                                   _store.Metrics.Any(m => string.Equals(m.Id, tag.Name, StringComparison.OrdinalIgnoreCase) ||
                                                           string.Equals(m.Name, tag.Name, StringComparison.OrdinalIgnoreCase));
                    if (!tag.Resolved) result.Warnings.Add($"图表系列引用的度量值不存在：{tag.Name}");
                    else if (!result.Metrics.Contains(tag.Name, StringComparer.OrdinalIgnoreCase)) result.Metrics.Add(tag.Name);
                    AddDistinct(result.Tags, seen, tag);
                }
            }
            catch (Exception ex)
            {
                result.Warnings.Add($"图表解析失败：{ex.Message}");
            }
            result.Charts.Add(info);
        }
    }

    private static void AddDistinct(List<TemplateTag> tags, HashSet<string> seen, TemplateTag tag)
    {
        var key = $"{tag.Kind}|{tag.Raw}|{tag.Location}";
        if (seen.Add(key)) tags.Add(tag);
    }
}
