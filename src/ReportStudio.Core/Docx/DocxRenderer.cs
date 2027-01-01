using System.Globalization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Storage;
using ReportStudio.Tables;
using ReportStudio.Tenancy;

namespace ReportStudio.Docx;

public sealed class DocxRenderer
{
    private static readonly Regex LoopTag = new(@"\{\{#t:([^}|]+?)\s*(?:\|[^}]*)?\}\}", RegexOptions.Compiled);
    private static readonly Regex LoopBlockStart = new(@"^\s*\{\{\s*#t:([^}|]+?)\s*(?:\|[^}]*)?\}\}\s*$", RegexOptions.Compiled);
    private static readonly Regex LoopBlockEnd = new(@"^\s*\{\{\s*/t:([^}|]+?)\s*\}\}\s*$", RegexOptions.Compiled);
    private static readonly Regex LayoutTag = new(@"\{\{\s*layout\.([A-Za-z0-9_-]+)\s*\}\}", RegexOptions.Compiled);

    /// <summary>Snapshot comparison tags: prev / prevDiff / prevPct / yoy / yoyDiff / yoyPct.</summary>
    private static readonly string[] SnapshotPrefixes = { "prevDiff", "prevPct", "yoyDiff", "yoyPct", "prev", "yoy" };

    private readonly ReportStore _store;
    private readonly XlsxService _xlsx;
    private readonly MetricEngine _metrics;
    private readonly TableEngine _tables;

    public DocxRenderer(ReportStore store, XlsxService xlsx, MetricEngine metrics, TableEngine tables)
    {
        _store = store;
        _xlsx = xlsx;
        _metrics = metrics;
        _tables = tables;
    }

    public byte[] Render(string templatePath, IReadOnlyDictionary<string, string>? parameters, List<string> warnings,
        RenderTrace? trace = null, SnapshotContext? snapshots = null)
    {
        var bytes = File.ReadAllBytes(templatePath);
        using var output = new MemoryStream();
        output.Write(bytes);
        output.Position = 0;

        using (var document = WordprocessingDocument.Open(output, true))
        using (var db = new DuckDbSession())
        {
            var cache = new Dictionary<string, MetricResult>(StringComparer.OrdinalIgnoreCase);
            ProcessTables(document, parameters, warnings, db, trace, snapshots);
            ProcessParagraphLoops(document, parameters, warnings, db, trace, snapshots);
            ProcessInline(document, parameters, warnings, db, cache, trace, snapshots);
            ProcessLayouts(document, parameters, warnings, db, trace, snapshots);
            ChartUpdater.Apply(document, _store, _metrics, db, parameters, warnings, trace, snapshots);
            document.MainDocumentPart?.Document.Save();
        }

        return output.ToArray();
    }

    // ---------------------------------------------------------------- tables

    private void ProcessTables(WordprocessingDocument document, IReadOnlyDictionary<string, string>? parameters,
        List<string> warnings, DuckDbSession db, RenderTrace? trace, SnapshotContext? snapshots)
    {
        var main = document.MainDocumentPart;
        if (main?.Document.Body is null) return;

        var series = new ColumnSeries();
        foreach (var table in main.Document.Body.Descendants<Table>().ToList())
        {
            foreach (var row in table.Elements<TableRow>().ToList())
            {
                var rowText = string.Concat(row.Descendants<Text>().Select(t => t.Text));
                var match = LoopTag.Match(rowText);
                if (!match.Success) continue;

                var sourceKey = match.Groups[1].Value.Trim();
                var data = LoadTableData(sourceKey, warnings, db, parameters, trace, snapshots,
                    out var keys, out var columnColors);
                if (data is null) continue;

                if (data.RowCount == 0)
                {
                    warnings.Add($"「{data.Name}」没有数据，已移除模板行。");
                    row.Remove();
                    continue;
                }

                for (var i = 0; i < data.RowCount; i++)
                {
                    var clone = (TableRow)row.CloneNode(true);
                    FillRow(clone, keys, data, i, warnings, series, columnColors);
                    if (i == data.SummaryRowIndex && data.SummaryRowBold) MakeRowBold(clone);
                    RelaxRowHeight(clone);
                    PreventRowSplit(clone);
                    row.InsertBeforeSelf(clone);
                }
                row.Remove();
            }
        }
    }

    /// <summary>
    /// Expands narrative paragraph loops: a standalone <c>{{#t:tableId}}</c> paragraph, one or more
    /// body paragraphs using <c>{{t:tableId.field}}</c>, then a standalone <c>{{/t:tableId}}</c>.
    /// The body paragraphs are repeated once per data row (keeping their paragraph style / list
    /// numbering) and the loop marker paragraphs are removed. Table-row loops are handled by
    /// <see cref="ProcessTables"/> instead; paragraphs inside Word tables are ignored here.
    /// </summary>
    private void ProcessParagraphLoops(WordprocessingDocument document, IReadOnlyDictionary<string, string>? parameters,
        List<string> warnings, DuckDbSession db, RenderTrace? trace, SnapshotContext? snapshots)
    {
        var main = document.MainDocumentPart;
        if (main?.Document.Body is null) return;

        var series = new ColumnSeries();
        var paragraphs = main.Document.Body.Descendants<Paragraph>()
            .Where(paragraph => !paragraph.Ancestors<Table>().Any())
            .ToList();
        for (var i = 0; i < paragraphs.Count; i++)
        {
            var open = paragraphs[i];
            var openMatch = LoopBlockStart.Match(ParagraphText(open));
            if (!openMatch.Success) continue;

            var sourceKey = openMatch.Groups[1].Value.Trim();
            var closeIndex = -1;
            for (var j = i + 1; j < paragraphs.Count; j++)
            {
                var endMatch = LoopBlockEnd.Match(ParagraphText(paragraphs[j]));
                if (endMatch.Success &&
                    string.Equals(endMatch.Groups[1].Value.Trim(), sourceKey, StringComparison.OrdinalIgnoreCase))
                {
                    closeIndex = j;
                    break;
                }
            }
            if (closeIndex < 0)
            {
                warnings.Add($"表格循环 {{{{#t:{sourceKey}}}}} 缺少对应的 {{{{/t:{sourceKey}}}}} 结束标签。");
                continue;
            }

            var body = paragraphs.GetRange(i + 1, closeIndex - i - 1);
            var data = LoadTableData(sourceKey, warnings, db, parameters, trace, snapshots,
                out var keys, out var columnColors);
            if (data is null)
            {
                i = closeIndex;
                continue;
            }

            if (data.RowCount == 0)
            {
                warnings.Add($"「{data.Name}」没有数据，已移除模板行。");
                foreach (var paragraph in body) paragraph.Remove();
                paragraphs[closeIndex].Remove();
                open.Remove();
                i = closeIndex;
                continue;
            }

            for (var rowIndex = 0; rowIndex < data.RowCount; rowIndex++)
            {
                foreach (var templateParagraph in body)
                {
                    var clone = (Paragraph)templateParagraph.CloneNode(true);
                    FillTableParagraph(clone, keys, data, rowIndex, warnings, series, columnColors);
                    open.InsertBeforeSelf(clone);
                }
            }
            foreach (var paragraph in body) paragraph.Remove();
            paragraphs[closeIndex].Remove();
            open.Remove();
            i = closeIndex;
        }
    }

    private static string ParagraphText(Paragraph paragraph) =>
        string.Concat(paragraph.Descendants<Text>().Select(t => t.Text));

    /// <summary>Resolves a table definition (or datasource) for a loop key; null when missing or failed.</summary>
    private TabularTable? LoadTableData(string sourceKey, List<string> warnings, DuckDbSession db,
        IReadOnlyDictionary<string, string>? parameters, RenderTrace? trace, SnapshotContext? snapshots,
        out HashSet<string> keys, out Dictionary<string, ColorSpec> columnColors)
    {
        keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sourceKey };
        columnColors = new Dictionary<string, ColorSpec>(StringComparer.OrdinalIgnoreCase);

        var definition = _store.Tables.FirstOrDefault(t =>
            string.Equals(t.Id, sourceKey, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Name, sourceKey, StringComparison.OrdinalIgnoreCase));

        if (definition is not null)
        {
            keys.Add(definition.Id);
            keys.Add(definition.Name);
            foreach (var column in definition.Columns ?? new List<TableColumn>())
            {
                if (string.IsNullOrWhiteSpace(column?.Name)) continue;
                if (ColorSpec.FromRule(column.ColorRule) is not { } spec) continue;
                columnColors[column.Name.Trim()] = spec;
            }
            try
            {
                var data = _tables.BuildColumnar(definition, db, parameters, snapshots);
                trace?.Table(definition.Id, data);
                warnings.AddRange(data.Warnings);
                return data;
            }
            catch (Exception ex)
            {
                warnings.Add($"表格「{definition.Name}」生成失败：{ex.Message}");
                return null;
            }
        }

        var source = _store.DataSources.FirstOrDefault(d =>
            string.Equals(d.Id, sourceKey, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(d.Name, sourceKey, StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            warnings.Add($"表格模板行引用的数据源或表格不存在：{sourceKey}");
            return null;
        }

        keys.Add(source.Id);
        keys.Add(source.Name);
        try
        {
            return _xlsx.ReadColumnar(source, parameters);
        }
        catch (Exception ex)
        {
            warnings.Add($"数据源「{source.Name}」读取失败：{ex.Message}");
            return null;
        }
    }

    private static void FillRow(TableRow row, HashSet<string> keys, TabularTable data, int index, List<string> warnings,
        ColumnSeries series, Dictionary<string, ColorSpec> columnColors)
    {
        foreach (var paragraph in row.Descendants<Paragraph>())
            FillTableParagraph(paragraph, keys, data, index, warnings, series, columnColors);
    }

    private static void FillTableParagraph(Paragraph paragraph, HashSet<string> keys, TabularTable data, int index,
        List<string> warnings, ColumnSeries series, Dictionary<string, ColorSpec> columnColors)
    {
        TagText.ReplaceColored(paragraph, tag =>
        {
            var (name, spec) = TagText.SplitFormat(tag);
            if (name.StartsWith("#t:", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("/t:", StringComparison.OrdinalIgnoreCase)) return new TagReplacement("");

            if (!name.StartsWith("t:", StringComparison.OrdinalIgnoreCase)) return null;
            var reference = name[2..].Trim();
            var dot = reference.IndexOf('.');
            if (dot <= 0) return null;
            var key = reference[..dot].Trim();
            var field = reference[(dot + 1)..].Trim();
            if (!keys.Contains(key)) return null;

            if (string.Equals(field, "__index", StringComparison.OrdinalIgnoreCase))
                return new TagReplacement((index + 1).ToString(CultureInfo.InvariantCulture));

            var col = data.IndexOf(field);
            if (col < 0)
            {
                warnings.Add($"「{data.Name}」中不存在字段「{field}」（表格标签 {{{{t:{reference}}}}}）。");
                return new TagReplacement("");
            }

            var (format, tagColors) = TagFormat.Split(spec);
            var value = data.GetValue(index, col);
            var text = TableFormatting.FormatCell(data.Columns[col], value, format);

            // Tag clauses win over the column preset, so a template can override one column.
            var colors = tagColors;
            if (columnColors.TryGetValue(field, out var preset)) colors = colors?.Merge(preset) ?? preset;

            // rank rules need the whole column, threshold rules only need this cell.
            string? color = null;
            if (colors is not null && ColumnSeries.TryNumber(value) is { } number)
                color = colors.Resolve(number, series.For(data, col));

            return new TagReplacement(text, color);
        });
    }

    /// <summary>
    /// Numeric values of one table column, used by <c>rank:</c> colour rules (top 3 red / bottom 3
    /// green). The summary row is excluded so the totals row cannot steal a rank.
    /// </summary>
    private sealed class ColumnSeries
    {
        private readonly Dictionary<string, List<double>> _cache = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<double> For(TabularTable data, int index)
        {
            var key = $"{data.Name}#{index}";
            if (_cache.TryGetValue(key, out var cached)) return cached;

            var values = new List<double>();
            for (var row = 0; row < data.RowCount; row++)
            {
                if (row == data.SummaryRowIndex) continue;
                var cell = data.GetValue(row, index);
                if (TryNumber(cell) is { } number) values.Add(number);
            }

            _cache[key] = values;
            return values;
        }

        public static double? TryNumber(object? value) => ColorSpec.ToNumber(value);
    }

    /// <summary>Renders the totals row bold (it is still a normal data row of the template).</summary>
    private static void MakeRowBold(TableRow row)
    {
        foreach (var run in row.Descendants<Run>())
        {
            run.RunProperties ??= new RunProperties();
            run.RunProperties.Bold = new Bold();
        }
    }

    /// <summary>
    /// A template row often pins an exact height (trHeight with hRule="exact"); cloning it would
    /// clip the text as soon as a cell needs more lines. Data rows grow instead.
    /// </summary>
    private static void RelaxRowHeight(TableRow row)
    {
        var height = row.GetFirstChild<TableRowProperties>()?.GetFirstChild<TableRowHeight>();
        if (height is null) return;
        if (height.HeightType is not null && height.HeightType.Value == HeightRuleValues.AtLeast) return;
        height.HeightType = HeightRuleValues.AtLeast;
    }

    /// <summary>Keeps a data row on one page instead of splitting its cells across a page break.</summary>
    private static void PreventRowSplit(TableRow row)
    {
        var props = row.GetFirstChild<TableRowProperties>();
        if (props is null)
        {
            props = new TableRowProperties();
            row.PrependChild(props);
        }
        if (props.Elements<CantSplit>().Any()) return;

        var cantSplit = new CantSplit();
        var after = props.Elements().FirstOrDefault(e =>
            e is TableRowHeight or TableHeader or TableCellSpacing or TableJustification or Hidden or TableRowPropertiesChange);
        if (after is not null) after.InsertBeforeSelf(cantSplit);
        else props.AppendChild(cantSplit);
    }

    // ---------------------------------------------------------------- inline tags

    private void ProcessInline(WordprocessingDocument document, IReadOnlyDictionary<string, string>? parameters,
        List<string> warnings, DuckDbSession db, Dictionary<string, MetricResult> cache,
        RenderTrace? trace, SnapshotContext? snapshots)
    {
        var main = document.MainDocumentPart;
        if (main is null) return;

        var paragraphs = new List<Paragraph>();
        if (main.Document.Body is not null) paragraphs.AddRange(main.Document.Body.Descendants<Paragraph>());
        foreach (var header in main.HeaderParts)
            if (header.Header is not null) paragraphs.AddRange(header.Header.Descendants<Paragraph>());
        foreach (var footer in main.FooterParts)
            if (footer.Footer is not null) paragraphs.AddRange(footer.Footer.Descendants<Paragraph>());

        var warned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        MetricResult Current(MetricDefinition metric)
        {
            if (!cache.TryGetValue(metric.Id, out var result))
            {
                result = _metrics.Evaluate(metric.Id, db, parameters);
                cache[metric.Id] = result;
            }
            trace?.Metric(result);
            return result;
        }

        MetricDefinition? FindMetric(string key) =>
            _store.Metrics.FirstOrDefault(m =>
                string.Equals(m.Id, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(m.Name, key, StringComparison.OrdinalIgnoreCase));

        foreach (var paragraph in paragraphs)
        {
            TagText.ReplaceColored(paragraph, tag =>
            {
                var (name, spec) = TagText.SplitFormat(tag);
                var (format, colors) = TagFormat.Split(spec);
                if (name.StartsWith("#t:", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("/t:", StringComparison.OrdinalIgnoreCase)) return new TagReplacement("");
                if (name.StartsWith("t:", StringComparison.OrdinalIgnoreCase))
                {
                    Warn(warned, warnings, $"表格字段标签 {{{{{name}}}}} 不在有效的表格循环内，未能替换。");
                    return null;
                }
                if (name.StartsWith("layout.", StringComparison.OrdinalIgnoreCase)) return null;

                if (name.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
                {
                    var key = name[2..].Trim();
                    var metric = FindMetric(key);
                    if (metric is null)
                    {
                        Warn(warned, warnings, $"度量值不存在：{key}");
                        return null;
                    }
                    try
                    {
                        var result = Current(metric);
                        if (result.IsSeries)
                        {
                            Warn(warned, warnings, $"度量值「{metric.Name}」是序列度量，不能用于行内标签。");
                            return new TagReplacement("—");
                        }

                        var text = RenderMetric(result.Value, format, metric.Format);
                        var color = colors is not null && ColumnSeries.TryNumber(result.Value) is { } numeric
                            ? colors.Resolve(numeric)
                            : null;
                        return new TagReplacement(text, color);
                    }
                    catch (Exception ex)
                    {
                        Warn(warned, warnings, $"度量值「{metric.Name}」计算失败：{ex.Message}");
                        return null;
                    }
                }

                var snapshotTag = SplitSnapshotTag(name);
                if (snapshotTag is not null)
                {
                    return new TagReplacement(ResolveSnapshotTag(snapshotTag.Value.Mode, snapshotTag.Value.Key, format,
                        snapshots, FindMetric, Current, warned, warnings));
                }

                if (name.StartsWith("p:", StringComparison.OrdinalIgnoreCase))
                {
                    var key = name[2..].Trim();
                    if (parameters is not null && parameters.TryGetValue(key, out var value)) return value;
                    Warn(warned, warnings, $"模板参数未提供：{key}");
                    return "";
                }

                if (name.Equals("now", StringComparison.OrdinalIgnoreCase))
                    return ValueFormatter.Format(DateTime.Now, format ?? "yyyy年M月d日");

                Warn(warned, warnings, $"未识别的标签：{{{{{tag}}}}}");
                return null;
            });
        }
    }

    private void ProcessLayouts(WordprocessingDocument document, IReadOnlyDictionary<string, string>? parameters,
        List<string> warnings, DuckDbSession db, RenderTrace? trace, SnapshotContext? snapshots)
    {
        var main = document.MainDocumentPart;
        if (main?.Document.Body is null) return;
        var warned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var paragraph in main.Document.Body.Descendants<Paragraph>().ToList())
        {
            var text = TagText.Text(paragraph);
            var match = LayoutTag.Match(text);
            if (!match.Success) continue;
            var key = match.Groups[1].Value.Trim();

            ReportTableLayout? layout = _store.TableLayouts.FirstOrDefault(item =>
                string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
            if (layout is null)
            {
                Warn(warned, warnings, $"表格布局不存在：{key}");
                TagText.ReplaceColored(paragraph, tag =>
                    tag.Trim().StartsWith("layout.", StringComparison.OrdinalIgnoreCase)
                        ? new TagReplacement($"[缺失表格布局:{key}]")
                        : null);
                continue;
            }
            var definition = _store.Tables.FirstOrDefault(item =>
                string.Equals(item.Id, layout.TableId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, layout.TableId, StringComparison.OrdinalIgnoreCase));
            if (definition is null)
            {
                Warn(warned, warnings, $"表格布局「{layout.Name}」绑定的数据表格不存在：{layout.TableId}");
                TagText.ReplaceColored(paragraph, tag =>
                    tag.Trim().StartsWith("layout.", StringComparison.OrdinalIgnoreCase)
                        ? new TagReplacement($"[错误布局:{key}]")
                        : null);
                continue;
            }

            try
            {
                var data = _tables.BuildColumnar(definition, db, parameters, snapshots);
                trace?.Table(definition.Id, data);
                warnings.AddRange(data.Warnings);
                var dataRows = data.EnumerateRows().ToList();
                var fullData = dataRows.Where((_, index) => index != data.SummaryRowIndex).ToList();
                var resolved = new ReportTableLayoutEngine().Resolve(layout, data, dataRows, data.SummaryRowIndex, fullData);
                warnings.AddRange(resolved.Warnings);
                var wordTable = TableLayoutExporter.BuildWordTable(resolved);
                TagText.ReplaceColored(paragraph, tag =>
                    tag.Trim().StartsWith("layout.", StringComparison.OrdinalIgnoreCase)
                        ? new TagReplacement("")
                        : null);
                if (string.IsNullOrWhiteSpace(TagText.Text(paragraph)))
                {
                    paragraph.InsertBeforeSelf(wordTable);
                    paragraph.Remove();
                }
                else
                {
                    paragraph.InsertAfterSelf(wordTable);
                }
            }
            catch (Exception ex)
            {
                Warn(warned, warnings, $"表格布局「{layout.Name}」生成失败：{ex.Message}");
                TagText.ReplaceColored(paragraph, tag =>
                    tag.Trim().StartsWith("layout.", StringComparison.OrdinalIgnoreCase)
                        ? new TagReplacement($"[错误布局:{key}]")
                        : null);
            }
        }
    }

    private static (string Mode, string Key)? SplitSnapshotTag(string name)
    {
        foreach (var mode in SnapshotPrefixes)
        {
            if (!name.StartsWith(mode + ":", StringComparison.OrdinalIgnoreCase)) continue;
            var key = name[(mode.Length + 1)..].Trim();
            // Accept both "{{prev:m_total}}" and "{{prev:m:m_total}}".
            if (key.StartsWith("m:", StringComparison.OrdinalIgnoreCase)) key = key[2..].Trim();
            return key.Length == 0 ? null : (mode.ToLowerInvariant(), key);
        }
        return null;
    }

    private static string? ResolveSnapshotTag(string mode, string key, string? format,
        SnapshotContext? snapshots, Func<string, MetricDefinition?> findMetric,
        Func<MetricDefinition, MetricResult> current, HashSet<string> warned, List<string> warnings)
    {
        var metric = findMetric(key);
        if (metric is null)
        {
            Warn(warned, warnings, $"度量值不存在：{key}");
            return null;
        }

        var isYoy = mode.StartsWith("yoy", StringComparison.OrdinalIgnoreCase);
        var label = isYoy ? "同比" : "环比";
        var snapshot = isYoy ? snapshots?.LastYear : snapshots?.Previous;
        if (snapshot is null)
        {
            Warn(warned, warnings, $"{label}：未找到{(isYoy ? "去年同期" : "上一期")}快照，{{{{{mode}:{key}}}}} 输出为空。");
            return "";
        }

        if (!snapshot.Metrics.TryGetValue(metric.Id, out var stored))
        {
            Warn(warned, warnings, $"{label}：快照 {snapshot.Period.Key} 中没有度量值「{metric.Name}」。");
            return "";
        }

        MetricResult? currentResult = null;
        try
        {
            currentResult = current(metric);
        }
        catch (Exception ex)
        {
            Warn(warned, warnings, $"{label}：度量值「{metric.Name}」本期计算失败：{ex.Message}");
        }

        if (mode is "prev" or "yoy")
        {
            if (stored.Series is not null)
            {
                Warn(warned, warnings, $"{label}：度量值「{metric.Name}」是序列度量，不能用于行内标签。");
                return "—";
            }
            return RenderMetric(stored.Value, format, metric.Format);
        }

        var isPct = mode.EndsWith("pct", StringComparison.OrdinalIgnoreCase);
        if (currentResult is null) return "";
        if (currentResult.IsSeries || stored.Series is not null)
        {
            Warn(warned, warnings, $"{label}：序列度量不能用于行内的变化值。");
            return "—";
        }

        var currentValue = ToNumber(currentResult.Value);
        var previousValue = ToNumber(stored.Value);
        if (currentValue is null || previousValue is null)
        {
            Warn(warned, warnings, $"{label}：度量值「{metric.Name}」不是数值，无法计算变化。");
            return "";
        }

        if (isPct)
        {
            if (Math.Abs(previousValue.Value) < 1e-12)
            {
                Warn(warned, warnings, $"{label}：「{metric.Name}」上期为 0，无法计算变化率。");
                return "";
            }
            var pct = (currentValue.Value - previousValue.Value) / Math.Abs(previousValue.Value);
            return MetricTagFormatter.Render(pct, format, "0.00%");
        }

        return MetricTagFormatter.Render(currentValue.Value - previousValue.Value, format, metric.Format);
    }

    /// <summary>Numbers go through the conditional formatter; text values keep their formatting.</summary>
    private static string RenderMetric(object? value, string? spec, string? fallbackFormat) =>
        value is null
            ? ""
            : ToNumber(value) is { } number
                ? MetricTagFormatter.Render(number, spec, fallbackFormat)
                : ValueFormatter.Format(value, MetricTagFormatter.Parse(spec).Format ?? fallbackFormat);

    private static double? ToNumber(object? value) => value switch
    {
        null => null,
        double number => number,
        int integer => integer,
        long longValue => longValue,
        decimal decimalValue => (double)decimalValue,
        string text when double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null
    };

    private static void Warn(HashSet<string> warned, List<string> warnings, string message)
    {
        if (warned.Add(message)) warnings.Add(message);
    }
}
