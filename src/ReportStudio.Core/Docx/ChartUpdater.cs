using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio.Docx;

/// <summary>Replaces native Word chart data (cached values + embedded workbook) from series-name tags.</summary>
public static class ChartUpdater
{
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly Regex Tag = new(@"^\{\{\s*m:([^}|]+?)\s*(?:\|\s*([^}]+?))?\s*\}\}$", RegexOptions.Compiled);
    private static readonly Regex TagAnywhere = new(@"\{\{\s*m:([^}|]+?)\s*(?:\|\s*([^}]+?))?\s*\}\}", RegexOptions.Compiled);
    private static readonly Regex SnapshotTag = new(@"^\{\{\s*(prev|prevDiff|yoy|yoyDiff)\s*:\s*([^}|]+?)\s*(?:\|\s*([^}]+?))?\s*\}\}$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CellRef = new(@"^(?:'((?:[^']|'')+)'|([^!]+))!\$?([A-Za-z]+)\$?(\d+)$", RegexOptions.Compiled);

    public static int Apply(WordprocessingDocument document, ReportStore store, MetricEngine engine,
        DuckDbSession db, IReadOnlyDictionary<string, string>? parameters, List<string> warnings,
        RenderTrace? trace = null, SnapshotContext? snapshots = null)
    {
        var main = document.MainDocumentPart;
        if (main is null) return 0;

        var parts = main.ChartParts.ToList();
        foreach (var header in main.HeaderParts) parts.AddRange(header.ChartParts);
        foreach (var footer in main.FooterParts) parts.AddRange(footer.ChartParts);

        var changed = 0;
        foreach (var chartPart in parts.DistinctBy(p => p.Uri))
        {
            try
            {
                changed += ApplyChart(chartPart, store, engine, db, parameters, warnings, trace, snapshots);
            }
            catch (Exception ex)
            {
                warnings.Add($"图表 {chartPart.Uri} 更新失败：{ex.Message}");
            }
        }
        return changed;
    }

    private static int ApplyChart(ChartPart chartPart, ReportStore store, MetricEngine engine, DuckDbSession db,
        IReadOnlyDictionary<string, string>? parameters, List<string> warnings, RenderTrace? trace, SnapshotContext? snapshots)
    {
        XDocument xml;
        using (var stream = chartPart.GetStream(FileMode.Open, FileAccess.Read))
            xml = XDocument.Load(stream);

        var root = xml.Root;
        if (root is null) return 0;

        var changed = 0;
        var boundAny = false;
        var seriesList = root.Descendants(C + "ser").ToList();

        foreach (var ser in seriesList)
        {
            var seriesName = ser.Element(C + "tx")?.Descendants(C + "v").FirstOrDefault()?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(seriesName)) continue;

            if (TryResolve(store, seriesName, out var metric, out var formatOverride))
            {
                if (ApplySeries(chartPart, ser, metric!, formatOverride, engine, db, parameters, warnings, trace))
                {
                    changed++;
                    boundAny = true;
                }
                continue;
            }

            if (snapshots is not null && TryResolveSnapshot(store, seriesName, out var snapshotMetric, out var mode, out var snapshotFormat))
            {
                if (ApplySnapshotSeries(chartPart, ser, snapshotMetric!, mode, snapshotFormat,
                        engine, db, parameters, snapshots, trace, warnings))
                {
                    changed++;
                    boundAny = true;
                }
            }
        }

        // Single-series charts (e.g. pie) often have no series name; the title can carry the tag.
        var titleEl = root.Descendants(C + "title").FirstOrDefault();
        var titleText = titleEl is null ? "" : string.Concat(titleEl.Descendants(A + "t").Select(t => t.Value));
        var titleTag = TagAnywhere.Match(titleText);
        if (titleTag.Success)
        {
            var boundByTitle = false;
            if (!boundAny && seriesList.Count == 1 &&
                TryResolve(store, titleTag.Value, out var metric, out var formatOverride))
            {
                boundByTitle = ApplySeries(chartPart, seriesList[0], metric!, formatOverride,
                    engine, db, parameters, warnings, trace);
                if (boundByTitle) changed++;
            }

            var cleaned = titleText.Replace(titleTag.Value, "").Trim();
            if (cleaned.Length == 0 && boundByTitle) cleaned = " ";
            SetTitle(titleEl, cleaned);
        }

        if (changed > 0)
        {
            using var stream = chartPart.GetStream(FileMode.Create, FileAccess.Write);
            xml.Save(stream);
        }
        return changed;
    }

    private static bool TryResolve(ReportStore store, string raw, out MetricDefinition? metric, out string? formatOverride)
    {
        metric = null;
        formatOverride = null;
        var trimmed = raw.Trim();
        var match = Tag.Match(trimmed);
        var key = match.Success ? match.Groups[1].Value.Trim() : trimmed;
        if (match.Success && match.Groups[2].Success)
            formatOverride = match.Groups[2].Value.Trim();

        metric = store.Metrics.FirstOrDefault(m => string.Equals(m.Id, key, StringComparison.OrdinalIgnoreCase))
                 ?? store.Metrics.FirstOrDefault(m => string.Equals(m.Name, key, StringComparison.OrdinalIgnoreCase));
        return metric is not null;
    }

    private static bool TryResolveSnapshot(ReportStore store, string raw,
        out MetricDefinition? metric, out string mode, out string? formatOverride)
    {
        metric = null;
        mode = "";
        formatOverride = null;

        var match = SnapshotTag.Match(raw.Trim());
        if (!match.Success) return false;

        mode = match.Groups[1].Value.ToLowerInvariant();
        var key = match.Groups[2].Value.Trim();
        // Accept both "{{prev:m_total}}" and "{{prev:m:m_total}}".
        if (key.StartsWith("m:", StringComparison.OrdinalIgnoreCase)) key = key[2..].Trim();
        if (match.Groups[3].Success) formatOverride = match.Groups[3].Value.Trim();

        metric = store.Metrics.FirstOrDefault(m => string.Equals(m.Id, key, StringComparison.OrdinalIgnoreCase))
                 ?? store.Metrics.FirstOrDefault(m => string.Equals(m.Name, key, StringComparison.OrdinalIgnoreCase));
        return metric is not null;
    }

    /// <summary>Binds a chart series to a previous-period (or last-year) snapshot, optionally as a difference.</summary>
    private static bool ApplySnapshotSeries(ChartPart chartPart, XElement ser, MetricDefinition metric, string mode,
        string? formatOverride, MetricEngine engine, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters,
        SnapshotContext snapshots, RenderTrace? trace, List<string> warnings)
    {
        var isYoy = mode.StartsWith("yoy", StringComparison.OrdinalIgnoreCase);
        var label = isYoy ? "同比" : "环比";
        var snapshot = isYoy ? snapshots.LastYear : snapshots.Previous;
        if (snapshot is null)
        {
            warnings.Add($"图表系列「{metric.Name}」{label}：未找到快照。");
            return false;
        }

        if (!snapshot.Metrics.TryGetValue(metric.Id, out var stored) || stored.Series is null)
        {
            warnings.Add($"图表系列「{metric.Name}」{label}：快照 {snapshot.Period.Key} 中没有该序列。");
            return false;
        }

        // Record the current series too, so this period's snapshot keeps the chain intact.
        MetricResult? current = null;
        try
        {
            current = engine.Evaluate(metric.Id, db, parameters);
            trace?.Metric(current);
        }
        catch (Exception ex)
        {
            warnings.Add($"图表系列「{metric.Name}」本期计算失败：{ex.Message}");
        }

        var series = new MetricSeries
        {
            Name = metric.Name,
            Categories = stored.Series.Categories.ToList(),
            Values = stored.Series.Values.ToList()
        };
        var displayName = metric.Name + (isYoy ? "（去年同期）" : "（上期）");

        if (mode.EndsWith("diff", StringComparison.OrdinalIgnoreCase))
        {
            if (current is null || !current.IsSeries || current.Series is null)
            {
                warnings.Add($"图表系列「{metric.Name}」{label}变化：本期不是序列度量，无法计算差值。");
                return false;
            }

            var previous = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < stored.Series.Categories.Count && i < stored.Series.Values.Count; i++)
                previous[stored.Series.Categories[i]] = stored.Series.Values[i];

            series.Categories = current.Series.Categories.ToList();
            series.Values = current.Series.Categories
                .Select((category, index) =>
                {
                    var value = index < current.Series.Values.Count ? current.Series.Values[index] : 0;
                    return value - (previous.TryGetValue(category, out var before) ? before : 0);
                })
                .ToList();
            displayName = metric.Name + (isYoy ? "（同比变化）" : "（环比变化）");
        }

        var catFormula = GetFormula(ser.Element(C + "cat"));
        var valFormula = GetFormula(ser.Element(C + "val"));
        var explicitFormat = string.IsNullOrWhiteSpace(formatOverride) ? metric.Format : formatOverride;
        var formatCode = string.IsNullOrWhiteSpace(explicitFormat) ? null : ValueFormatter.ToExcelFormatCode(explicitFormat);

        ReplaceCategories(ser, series.Categories);
        ReplaceValues(ser, series.Values, formatCode);
        ReplaceSeriesName(ser, displayName);
        UpdateEmbeddedWorkbook(chartPart, catFormula, valFormula, series, formatCode, warnings);
        return true;
    }

    private static bool ApplySeries(ChartPart chartPart, XElement ser, MetricDefinition metric, string? formatOverride,
        MetricEngine engine, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters, List<string> warnings,
        RenderTrace? trace = null)
    {
        MetricResult result;
        try
        {
            result = engine.Evaluate(metric.Id, db, parameters);
            trace?.Metric(result);
        }
        catch (Exception ex)
        {
            warnings.Add($"图表系列「{metric.Name}」计算失败：{ex.Message}");
            return false;
        }

        if (!result.IsSeries || result.Series is null)
        {
            warnings.Add($"图表系列「{metric.Name}」不是序列度量，需要配置分组字段。");
            return false;
        }

        var series = result.Series;
        var catFormula = GetFormula(ser.Element(C + "cat"));
        var valFormula = GetFormula(ser.Element(C + "val"));

        // A format written in the tag wins over the metric default; without either, keep
        // whatever number format the template author already applied to the chart.
        var explicitFormat = string.IsNullOrWhiteSpace(formatOverride) ? metric.Format : formatOverride;
        var formatCode = string.IsNullOrWhiteSpace(explicitFormat) ? null : ValueFormatter.ToExcelFormatCode(explicitFormat);

        ReplaceCategories(ser, series.Categories);
        ReplaceValues(ser, series.Values, formatCode);
        ReplaceSeriesName(ser, metric.Name);
        UpdateEmbeddedWorkbook(chartPart, catFormula, valFormula, series, formatCode, warnings);
        return true;
    }

    private static void SetTitle(XElement? titleEl, string text)
    {
        if (titleEl is null) return;
        var texts = titleEl.Descendants(A + "t").ToList();
        if (texts.Count == 0)
        {
            var rich = titleEl.Descendants(C + "rich").FirstOrDefault() ?? titleEl.Descendants(A + "p").FirstOrDefault();
            if (rich is null) return;
            rich.Add(new XElement(A + "r", new XElement(A + "t", text)));
            return;
        }
        texts[0].Value = text;
        for (var i = 1; i < texts.Count; i++) texts[i].Value = "";
    }

    private static string? GetFormula(XElement? reference) =>
        reference?.Descendants(C + "f").FirstOrDefault()?.Value;

    private static void ReplaceCategories(XElement ser, List<string> categories)
    {
        var existing = ser.Element(C + "cat");
        var formula = GetFormula(existing);
        var cat = new XElement(C + "cat",
            new XElement(C + "strRef",
                formula is null ? null : new XElement(C + "f", formula),
                BuildStrCache(categories)));
        existing?.Remove();
        var val = ser.Element(C + "val");
        if (val is not null) val.AddBeforeSelf(cat);
        else ser.Add(cat);
    }

    private static void ReplaceValues(XElement ser, List<double> values, string? formatCode)
    {
        var existing = ser.Element(C + "val");
        var formula = existing?.Descendants(C + "f").FirstOrDefault()?.Value;
        var code = formatCode
                   ?? existing?.Descendants(C + "formatCode").FirstOrDefault()?.Value
                   ?? "General";

        var numRef = new XElement(C + "numRef");
        if (formula is not null) numRef.Add(new XElement(C + "f", formula));
        numRef.Add(new XElement(C + "numCache",
            new XElement(C + "formatCode", code),
            new XElement(C + "ptCount", new XAttribute("val", values.Count)),
            values.Select((v, i) => new XElement(C + "pt",
                new XAttribute("idx", i),
                new XElement(C + "v", v.ToString("R", CultureInfo.InvariantCulture))))));

        var replacement = new XElement(C + "val", numRef);
        existing?.Remove();
        var tail = ser.Elements().FirstOrDefault(e => e.Name == C + "shape" || e.Name == C + "extLst");
        if (tail is not null) tail.AddBeforeSelf(replacement);
        else ser.Add(replacement);
    }

    private static XElement BuildStrCache(List<string> categories) =>
        new(C + "strCache",
            new XElement(C + "ptCount", new XAttribute("val", categories.Count)),
            categories.Select((c, i) => new XElement(C + "pt",
                new XAttribute("idx", i),
                new XElement(C + "v", c ?? ""))));

    private static void ReplaceSeriesName(XElement ser, string name)
    {
        var tx = ser.Element(C + "tx");
        if (tx is null)
        {
            tx = new XElement(C + "tx");
            var order = ser.Element(C + "order");
            if (order is not null) order.AddAfterSelf(tx); else ser.AddFirst(tx);
        }
        var values = tx.Descendants(C + "v").ToList();
        if (values.Count == 0)
        {
            // CT_SerTx accepts either c:strRef or a plain c:v literal.
            tx.RemoveNodes();
            tx.Add(new XElement(C + "v", name));
        }
        else
        {
            foreach (var v in values) v.Value = name;
        }
    }

    private static void UpdateEmbeddedWorkbook(ChartPart chartPart, string? catFormula, string? valFormula,
        MetricSeries series, string? formatCode, List<string> warnings)
    {
        var embedded = chartPart.Parts.Select(p => p.OpenXmlPart).OfType<EmbeddedPackagePart>().FirstOrDefault();
        if (embedded is null) return;

        try
        {
            using var input = new MemoryStream();
            using (var src = embedded.GetStream())
                src.CopyTo(input);
            input.Position = 0;

            using var wb = new XLWorkbook(input);
            var catCell = ParseCell(catFormula) ?? ("Sheet1", 2, 1);
            var valCell = ParseCell(valFormula) ?? ("Sheet1", 2, 2);

            var catSheet = FindSheet(wb, catCell.Sheet);
            var valSheet = FindSheet(wb, valCell.Sheet);

            for (var i = 0; i < series.Categories.Count; i++)
                catSheet.Cell(catCell.Row + i, catCell.Column).Value = series.Categories[i];
            for (var i = 0; i < series.Values.Count; i++)
            {
                var cell = valSheet.Cell(valCell.Row + i, valCell.Column);
                cell.Value = series.Values[i];
                // Keep "edit data" in Word consistent with the chart and the report text.
                if (!string.IsNullOrWhiteSpace(formatCode) && formatCode != "General")
                    cell.Style.NumberFormat.Format = formatCode;
            }

            using var output = new MemoryStream();
            wb.SaveAs(output);
            output.Position = 0;
            embedded.FeedData(output);
        }
        catch (Exception ex)
        {
            warnings.Add($"图表内嵌工作簿更新失败（图表缓存已更新）：{ex.Message}");
        }
    }

    private static IXLWorksheet FindSheet(XLWorkbook wb, string name)
    {
        var sheet = wb.Worksheets.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
        return sheet ?? wb.Worksheets.First();
    }

    private static (string Sheet, int Row, int Column)? ParseCell(string? formula)
    {
        if (string.IsNullOrWhiteSpace(formula)) return null;
        var first = formula.Split(':')[0].Trim();
        var m = CellRef.Match(first);
        if (!m.Success) return null;
        var sheet = m.Groups[1].Success ? m.Groups[1].Value.Replace("''", "'") : m.Groups[2].Value.Trim();
        return (sheet, int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture), ColumnNumber(m.Groups[3].Value));
    }

    private static int ColumnNumber(string letters)
    {
        var n = 0;
        foreach (var ch in letters.ToUpperInvariant())
            n = n * 26 + (ch - 'A' + 1);
        return n;
    }
}
