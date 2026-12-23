using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Tables;
using D = DocumentFormat.OpenXml.Drawing;

namespace ReportStudio.Rendering;

/// <summary>
/// Renders .pptx templates: replaces <c>{{params.x}}</c> / <c>{{metric.id}}</c> text,
/// turns a <c>{{table.id}}</c> shape into a real table, and refreshes chart series.
/// </summary>
public sealed class PptxRenderer
{
    private static readonly Regex MetricTag = new(@"\{\{metric\.([A-Za-z0-9_-]+)\}\}", RegexOptions.Compiled);
    private static readonly Regex TableTag = new(@"\{\{table\.([A-Za-z0-9_-]+)\}\}", RegexOptions.Compiled);
    private static readonly Regex FullTableTag = new(@"^\{\{\s*table\.([A-Za-z0-9_-]+)\s*\}\}$", RegexOptions.Compiled);
    private static readonly Regex SeriesTag1 = new(@"\{\{\s*metric\.([A-Za-z0-9_-]+)\s*\}\}", RegexOptions.Compiled);
    private static readonly Regex SeriesTag2 = new(@"\{\{\s*m:([A-Za-z0-9_-]+)\s*(?:\|[^}]*)?\}\}", RegexOptions.Compiled);
    private static readonly XNamespace Cns = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    private readonly MetricEngine _metrics;
    private readonly TableEngine _tables;

    public PptxRenderer(MetricEngine metrics, TableEngine tables)
    {
        _metrics = metrics;
        _tables = tables;
    }

    public void Render(string templatePath, string outputPath,
        Func<string, MetricDefinition?> findMetric,
        Func<string, TableDefinition?> findTable,
        IReadOnlyDictionary<string, string>? parameters,
        List<string> warnings,
        RenderTrace? trace = null)
    {
        File.Copy(templatePath, outputPath, overwrite: true);
        try
        {
            using var doc = PresentationDocument.Open(outputPath, true);
            if (doc.PresentationPart?.SlideParts == null) return;

            var metricIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tableIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var slidePart in doc.PresentationPart.SlideParts)
            {
                foreach (var text in slidePart.Slide.Descendants<D.Text>())
                {
                    foreach (Match match in MetricTag.Matches(text.Text ?? "")) metricIds.Add(match.Groups[1].Value);
                    foreach (Match match in TableTag.Matches(text.Text ?? "")) tableIds.Add(match.Groups[1].Value);
                }
            }

            var metricReplacements = BuildMetricReplacements(metricIds, findMetric, parameters, warnings, trace);
            var (tableReplacements, tableData) = BuildTableReplacements(tableIds, findTable, parameters, warnings, trace);

            // Replace a shape whose whole text is {{table.id}} with a real table.
            var replacedTableIds = ReplaceTableShapes(doc, tableData, tableReplacements, warnings);

            foreach (var slidePart in doc.PresentationPart.SlideParts)
            {
                foreach (var paragraph in slidePart.Slide.Descendants<D.Paragraph>())
                {
                    var runs = paragraph.Descendants<D.Text>().ToList();
                    if (runs.Count == 0) continue;

                    var fullText = string.Concat(runs.Select(r => r.Text ?? ""));
                    var newText = ReplaceText(fullText, parameters, metricReplacements, tableReplacements, replacedTableIds);
                    if (newText == fullText) continue;

                    runs[0].Text = newText;
                    for (var i = 1; i < runs.Count; i++) runs[i].Text = "";
                }

                foreach (var text in slidePart.Slide.Descendants<D.Text>())
                {
                    if (text.Ancestors<D.Paragraph>().Any()) continue;
                    var original = text.Text ?? "";
                    var updated = ReplaceText(original, parameters, metricReplacements, tableReplacements, replacedTableIds);
                    if (updated != original) text.Text = updated;
                }
            }

            UpdateCharts(doc, findMetric, parameters, warnings, trace);
            warnings.Add("PPTX模板：已尝试替换占位并更新图表序列（MVP）。");
        }
        catch (Exception ex)
        {
            warnings.Add($"PPTX处理失败：{ex.Message}");
        }
    }

    // ---------------------------------------------------------------- text

    private static string ReplaceText(string text,
        IReadOnlyDictionary<string, string>? parameters,
        Dictionary<string, string> metrics,
        Dictionary<string, string> tables,
        HashSet<string> replacedTableIds)
    {
        var result = text;
        if (parameters is not null)
        {
            foreach (var (key, value) in parameters)
            {
                result = result.Replace("{{params." + key + "}}", value ?? "");
                result = result.Replace("{{" + key + "}}", value ?? "");
            }
        }
        foreach (var (id, value) in metrics)
            result = result.Replace("{{metric." + id + "}}", value);
        foreach (var (id, value) in tables)
        {
            if (replacedTableIds.Contains(id)) continue;
            result = result.Replace("{{table." + id + "}}", value);
        }
        return result;
    }

    private Dictionary<string, string> BuildMetricReplacements(HashSet<string> ids,
        Func<string, MetricDefinition?> findMetric,
        IReadOnlyDictionary<string, string>? parameters,
        List<string> warnings,
        RenderTrace? trace)
    {
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (ids.Count == 0) return replacements;

        using var db = new DuckDbSession();
        foreach (var id in ids)
        {
            var metric = findMetric(id);
            if (metric is null)
            {
                warnings.Add($"PPTX模板中的度量不存在：{id}");
                replacements[id] = $"[缺失度量:{id}]";
                continue;
            }

            try
            {
                var result = _metrics.EvaluateDefinition(metric, db, parameters);
                trace?.Metric(result);
                if (result.IsSeries && result.Series is not null)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("分类 | 值");
                    var categories = result.Series.Categories ?? new List<string>();
                    var values = result.Series.Values ?? new List<double>();
                    var count = Math.Min(categories.Count, values.Count);
                    for (var i = 0; i < Math.Min(count, 20); i++)
                        sb.AppendLine($"{categories[i]} | {values[i]}");
                    if (count > 20) sb.Append($"... 共{count}项");
                    replacements[id] = sb.ToString().TrimEnd();
                }
                else
                {
                    replacements[id] = result.Display ?? result.Value?.ToString() ?? "";
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"度量 {id} 计算失败：{ex.Message}");
                replacements[id] = $"[错误:{id}]";
            }
        }
        return replacements;
    }

    private (Dictionary<string, string> Replacements, Dictionary<string, TabularTable?> Data) BuildTableReplacements(
        HashSet<string> ids, Func<string, TableDefinition?> findTable,
        IReadOnlyDictionary<string, string>? parameters, List<string> warnings, RenderTrace? trace)
    {
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var data = new Dictionary<string, TabularTable?>(StringComparer.OrdinalIgnoreCase);
        if (ids.Count == 0) return (replacements, data);

        using var db = new DuckDbSession();
        foreach (var id in ids)
        {
            var table = findTable(id);
            if (table is null)
            {
                warnings.Add($"PPTX模板中的表格不存在：{id}");
                replacements[id] = $"[缺失表格:{id}]";
                data[id] = null;
                continue;
            }

            try
            {
                var tableData = _tables.BuildColumnar(table, db, parameters);
                trace?.Table(table.Id, tableData);
                data[id] = tableData;
                var sb = new StringBuilder();
                sb.Append(string.Join(" | ", tableData.Columns.Select(c => c.Name)));
                sb.AppendLine();
                var previewIndex = 0;
                foreach (var row in tableData.EnumerateRows())
                {
                    if (previewIndex++ >= 20) break;
                    sb.Append(string.Join(" | ", row.Select((cell, i) => TableFormatting.FormatCell(tableData.Columns[i], cell))));
                    sb.AppendLine();
                }
                if (tableData.RowCount > 20) sb.Append($"... 共{tableData.RowCount}行");
                replacements[id] = sb.ToString().TrimEnd();
            }
            catch (Exception ex)
            {
                warnings.Add($"表格 {id} 构建失败：{ex.Message}");
                replacements[id] = $"[错误表格:{id}]";
                data[id] = null;
            }
        }
        return (replacements, data);
    }

    // ---------------------------------------------------------------- tables

    private static HashSet<string> ReplaceTableShapes(PresentationDocument doc,
        Dictionary<string, TabularTable?> tableData,
        Dictionary<string, string> tableReplacements,
        List<string> warnings)
    {
        var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (doc.PresentationPart?.SlideParts == null) return replaced;

        // Read style from the template's example table (shape name contains "table_style").
        List<long>? styleColWidths = null;
        string? styleTableStyleId = null;
        List<D.TableCellProperties?>? headerCells = null;
        List<D.TableCellProperties?>? dataCells = null;

        foreach (var slidePart in doc.PresentationPart.SlideParts)
        {
            foreach (var frame in slidePart.Slide.Descendants<GraphicFrame>())
            {
                var name = frame.NonVisualGraphicFrameProperties?.NonVisualDrawingProperties?.Name?.Value ?? "";
                if (name.IndexOf("table_style", StringComparison.OrdinalIgnoreCase) < 0) continue;

                var table = frame.Graphic?.GraphicData?.GetFirstChild<D.Table>();
                if (table == null) continue;

                styleTableStyleId = table.TableProperties?.GetFirstChild<D.TableStyleId>()?.InnerText;
                var gridColumns = table.TableGrid?.Elements<D.GridColumn>().ToList();
                if (gridColumns is { Count: > 0 })
                    styleColWidths = gridColumns.Select(gc => gc.Width?.Value ?? 0L).Where(w => w > 0).ToList();

                var rows = table.Elements<D.TableRow>().ToList();
                if (rows.Count > 0)
                    headerCells = rows[0].Elements<D.TableCell>()
                        .Select(tc => tc.TableCellProperties?.CloneNode(true) as D.TableCellProperties).ToList();
                if (rows.Count > 1)
                    dataCells = rows[1].Elements<D.TableCell>()
                        .Select(tc => tc.TableCellProperties?.CloneNode(true) as D.TableCellProperties).ToList();
                break;
            }
            if (styleColWidths != null || styleTableStyleId != null || headerCells != null) break;
        }

        if (headerCells != null || dataCells != null)
            warnings.Add("PPTX表格：已从模板示例表格读取单元格样式（表头/数据行）。");
        else if (styleColWidths != null)
            warnings.Add("PPTX表格：已从模板中名含 table_style 的示例表格读取列宽比例。");
        else if (styleTableStyleId != null)
            warnings.Add("PPTX表格：已从模板示例表格读取表格样式引用。");

        foreach (var slidePart in doc.PresentationPart.SlideParts)
        {
            var shapeTree = slidePart.Slide.CommonSlideData?.ShapeTree;
            if (shapeTree == null) continue;

            var shapes = new List<(Shape Shape, string Id)>();
            foreach (var shape in shapeTree.Elements<Shape>().ToList())
            {
                var textBody = shape.TextBody;
                if (textBody == null) continue;
                var text = string.Concat(textBody.Descendants<D.Text>().Select(t => t.Text ?? "")).Trim();
                var match = FullTableTag.Match(text);
                if (match.Success) shapes.Add((shape, match.Groups[1].Value));
            }

            foreach (var (shape, id) in shapes)
            {
                if (!tableData.TryGetValue(id, out var data) || data is null)
                {
                    warnings.Add($"PPTX表格 {id} 无数据，无法生成表格形状，将使用文本摘要。");
                    continue;
                }

                try
                {
                    var transform = shape.ShapeProperties?.Transform2D;
                    var x = transform?.Offset?.X?.Value ?? 914400L;
                    var y = transform?.Offset?.Y?.Value ?? 914400L;
                    var cx = transform?.Extents?.Cx?.Value ?? 8229600L;
                    var cy = transform?.Extents?.Cy?.Value ?? 4114800L;

                    var frame = CreateTableFrame(id, data, x, y, cx, cy, styleColWidths, styleTableStyleId, headerCells, dataCells);
                    shapeTree.InsertBefore(frame, shape);
                    shape.Remove();
                    replaced.Add(id);
                }
                catch (Exception ex)
                {
                    warnings.Add($"PPTX表格 {id} 生成表格形状失败，将使用文本摘要：{ex.Message}");
                }
            }
        }

        if (styleColWidths == null && styleTableStyleId == null && headerCells == null && dataCells == null)
            warnings.Add("PPTX表格：未找到名含 table_style 的示例表格，使用内置默认表格样式。");

        return replaced;
    }

    private static GraphicFrame CreateTableFrame(string name, TabularTable data, long x, long y, long cx, long cy,
        List<long>? styleColWidths, string? styleTableStyleId,
        List<D.TableCellProperties?>? headerCells, List<D.TableCellProperties?>? dataCells)
    {
        var table = new D.Table();
        var properties = new D.TableProperties();
        properties.RemoveAllChildren<D.TableStyleId>();
        properties.AppendChild(new D.TableStyleId(string.IsNullOrWhiteSpace(styleTableStyleId)
            ? "{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}"
            : styleTableStyleId));
        table.Append(properties);

        var columns = Math.Max(1, data.Columns.Count);
        var grid = new D.TableGrid();
        if (styleColWidths is { Count: > 0 })
        {
            var widths = styleColWidths.Take(columns).ToList();
            while (widths.Count < columns) widths.Add(widths.Count > 0 ? widths[^1] : 1L);
            var sum = widths.Sum();
            if (sum <= 0) sum = columns;
            long used = 0;
            for (var i = 0; i < columns; i++)
            {
                var width = i == columns - 1 ? (cx - used) : (long)Math.Round(cx * (double)widths[i] / sum);
                if (width < 1) width = 1;
                used += width;
                grid.Append(new D.GridColumn { Width = width });
            }
        }
        else
        {
            var width = cx / columns;
            for (var c = 0; c < columns; c++) grid.Append(new D.GridColumn { Width = width });
        }
        table.Append(grid);

        var headerRow = new D.TableRow { Height = 370840L };
        for (var c = 0; c < columns; c++)
        {
            var text = c < data.Columns.Count ? (data.Columns[c].Name ?? "") : "";
            var cellProperties = headerCells != null && c < headerCells.Count
                ? headerCells[c]?.CloneNode(true) as D.TableCellProperties
                : null;
            headerRow.Append(MakeCell(text, true, cellProperties));
        }
        table.Append(headerRow);

        var rowCount = Math.Min(data.RowCount, 50);
        for (var r = 0; r < rowCount; r++)
        {
            var row = new D.TableRow { Height = 370840L };
            for (var c = 0; c < columns; c++)
            {
                var text = c < data.Columns.Count
                    ? TableFormatting.FormatCell(data.Columns[c], data.GetValue(r, c))
                    : "";
                var cellProperties = dataCells != null && c < dataCells.Count
                    ? dataCells[c]?.CloneNode(true) as D.TableCellProperties
                    : null;
                row.Append(MakeCell(text, r == data.SummaryRowIndex && data.SummaryRowBold, cellProperties));
            }
            table.Append(row);
        }

        var frame = new GraphicFrame();
        frame.Append(new NonVisualGraphicFrameProperties(
            new NonVisualDrawingProperties { Id = 1U, Name = $"Table_{name}" },
            new NonVisualGraphicFrameDrawingProperties(),
            new ApplicationNonVisualDrawingProperties()));
        frame.Append(new Transform(
            new D.Offset { X = x, Y = y },
            new D.Extents { Cx = cx, Cy = cy }));
        var graphic = new D.Graphic();
        var graphicData = new D.GraphicData { Uri = "http://schemas.openxmlformats.org/drawingml/2006/table" };
        graphicData.Append(table);
        graphic.Append(graphicData);
        frame.Append(graphic);
        return frame;
    }

    private static D.TableCell MakeCell(string text, bool isHeader, D.TableCellProperties? template)
    {
        var cell = new D.TableCell();
        var textBody = new D.TextBody();
        textBody.Append(new D.BodyProperties());
        textBody.Append(new D.ListStyle());
        var paragraph = new D.Paragraph();
        if (isHeader)
            paragraph.Append(new D.Run(new D.RunProperties { Bold = true }, new D.Text(text ?? "")));
        else
            paragraph.Append(new D.Run(new D.Text(text ?? "")));
        textBody.Append(paragraph);
        cell.Append(textBody);
        cell.Append(template ?? new D.TableCellProperties());
        return cell;
    }

    // ---------------------------------------------------------------- charts

    private void UpdateCharts(PresentationDocument doc,
        Func<string, MetricDefinition?> findMetric,
        IReadOnlyDictionary<string, string>? parameters,
        List<string> warnings,
        RenderTrace? trace)
    {
        if (doc.PresentationPart?.SlideParts == null) return;
        var chartParts = doc.PresentationPart.SlideParts.SelectMany(sp => sp.ChartParts).DistinctBy(cp => cp.Uri).ToList();

        foreach (var chartPart in chartParts)
        {
            try
            {
                XDocument xml;
                using (var stream = chartPart.GetStream(FileMode.Open, FileAccess.Read))
                    xml = XDocument.Load(stream);

                var root = xml.Root;
                if (root == null) continue;

                var changed = false;
                foreach (var series in root.Descendants(Cns + "ser").ToList())
                {
                    var nameElement = series.Element(Cns + "tx")?.Descendants(Cns + "v").FirstOrDefault();
                    var seriesName = nameElement?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(seriesName)) continue;

                    var metricId = SeriesTag1.Match(seriesName) is { Success: true } m1 ? m1.Groups[1].Value
                        : SeriesTag2.Match(seriesName) is { Success: true } m2 ? m2.Groups[1].Value
                        : null;
                    if (metricId is null) continue;

                    var metric = findMetric(metricId);
                    if (metric is null)
                    {
                        warnings.Add($"PPTX图表中的度量不存在：{metricId}");
                        continue;
                    }

                    try
                    {
                        using var db = new DuckDbSession();
                        var result = _metrics.EvaluateDefinition(metric, db, parameters);
                        if (!result.IsSeries || result.Series is null)
                        {
                            warnings.Add($"PPTX图表系列「{metric.Name}」不是序列度量");
                            continue;
                        }
                        trace?.Metric(result);
                        ReplaceChartCategoriesAndValues(series, result.Series.Categories ?? new List<string>(),
                            result.Series.Values ?? new List<double>());
                        if (nameElement != null) nameElement.Value = metric.Name ?? metricId;
                        changed = true;
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"PPTX图表系列「{metric.Name}」更新失败：{ex.Message}");
                    }
                }

                if (changed)
                {
                    using var stream = chartPart.GetStream(FileMode.Create, FileAccess.Write);
                    xml.Save(stream);
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"PPTX图表 {chartPart.Uri} 更新失败：{ex.Message}");
            }
        }
    }

    private static void ReplaceChartCategoriesAndValues(XElement series, List<string> categories, List<double> values)
    {
        series.Element(Cns + "cat")?.Remove();
        var cat = new XElement(Cns + "cat",
            new XElement(Cns + "strRef",
                new XElement(Cns + "strCache",
                    new XElement(Cns + "ptCount", new XAttribute("val", categories.Count)),
                    categories.Select((c, i) => new XElement(Cns + "pt", new XAttribute("idx", i), new XElement(Cns + "v", c ?? ""))))));
        var valueElement = series.Element(Cns + "val");
        if (valueElement != null) valueElement.AddBeforeSelf(cat); else series.Add(cat);

        valueElement?.Remove();
        series.Add(new XElement(Cns + "val",
            new XElement(Cns + "numRef",
                new XElement(Cns + "numCache",
                    new XElement(Cns + "formatCode", "General"),
                    new XElement(Cns + "ptCount", new XAttribute("val", values.Count)),
                    values.Select((v, i) => new XElement(Cns + "pt", new XAttribute("idx", i),
                        new XElement(Cns + "v", v.ToString("R", CultureInfo.InvariantCulture))))))));
    }
}
