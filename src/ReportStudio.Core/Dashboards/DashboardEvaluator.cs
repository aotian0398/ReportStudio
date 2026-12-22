using System.Globalization;
using ReportStudio.Data;
using ReportStudio.Parameters;
using ReportStudio.Rendering;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Tables;

namespace ReportStudio.Dashboards;

public sealed class DashboardCardData
{
    public string CardId { get; set; } = "";
    public string? Error { get; set; }
    public DashboardMetricData? Metric { get; set; }
    public DashboardTableData? Table { get; set; }
    /// <summary>Resolved {{key}} values for text cards.</summary>
    public Dictionary<string, string> Placeholders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Current value of a parameter input card (export renders it as text).</summary>
    public string? ParamValue { get; set; }
    /// <summary>Input control resolved from the project parameter type (number / bool / date / enum / text).</summary>
    public string? ParamInput { get; set; }
    public List<string> ParamOptions { get; set; } = new();
    /// <summary>Enum parameter that allows several values (the stored value is a JSON array).</summary>
    public bool ParamMultiple { get; set; }
    public List<string> ParamValues { get; set; } = new();
}

public sealed class DashboardPointData
{
    public string Label { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    /// <summary>Bubble size; 0 means a fixed radius.</summary>
    public double Size { get; set; }
}

public sealed class DashboardMetricData
{
    public string? Display { get; set; }
    public double? Value { get; set; }
    public string? Unit { get; set; }
    public bool IsSeries { get; set; }
    public List<string> Categories { get; set; } = new();
    public List<double> Values { get; set; } = new();
    /// <summary>Values formatted with the card/metric format (used by charts).</summary>
    public List<string> ValueLabels { get; set; } = new();
    /// <summary>Multiple named series for grouped bar / multi-line charts; empty for legacy single-series data.</summary>
    public List<DashboardSeriesData> Series { get; set; } = new();
    /// <summary>Scatter / bubble points (table-driven charts).</summary>
    public List<DashboardPointData> Points { get; set; } = new();

    /// <summary>Column that produced <see cref="Categories"/> — used by dashboard cross-filtering.</summary>
    public string? CategoryField { get; set; }

    /// <summary>Heatmap row labels (Y axis); <see cref="Categories"/> holds the column labels.</summary>
    public List<string> RowCategories { get; set; } = new();

    /// <summary>Heatmap cells: X/Y are indexes into Categories / RowCategories.</summary>
    public List<DashboardHeatCell> HeatCells { get; set; } = new();
    public string? XAxis { get; set; }
    public string? YAxis { get; set; }
    public string? SizeAxis { get; set; }
}

/// <summary>One named series inside a multi-series chart.</summary>
public sealed class DashboardSeriesData
{
    public string Name { get; set; } = "";
    public List<double> Values { get; set; } = new();
    public List<string> ValueLabels { get; set; } = new();
}

/// <summary>
/// Dashboard cross-filter: a category picked on one card narrows the others. The source card is
/// left untouched so the selection stays visible.
/// </summary>
public sealed record DashboardCrossFilter(string CardId, string Field, IReadOnlyList<string> Values)
{
    public DashboardCrossFilter(string cardId, string field, string value)
        : this(cardId, field, new[] { value })
    {
    }

    /// <summary>True when the cell/category belongs to the picked set (case-insensitive).</summary>
    public bool Matches(string? candidate)
    {
        var text = (candidate ?? "").Trim();
        return Values.Any(value => string.Equals(value, text, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class DashboardHeatCell
{
    public int X { get; set; }
    public int Y { get; set; }
    public double Value { get; set; }
    public string Label { get; set; } = "";
}

public sealed class DashboardTableData
{
    public List<string> Columns { get; set; } = new();
    public List<List<string>> Rows { get; set; } = new();

    /// <summary>Optional column widths in pixels, parallel to <see cref="Columns"/>.</summary>
    public List<int?> Widths { get; set; } = new();

    /// <summary>How many leading columns are frozen (0 = none).</summary>
    public int FreezeColumns { get; set; }

    /// <summary>Displayed-row index of the totals row (pinned first/last), or -1 when none.</summary>
    public int SummaryRowIndex { get; set; } = -1;

    public bool SummaryRowBold { get; set; }

    /// <summary>Per-cell font colour (hex, no '#'), parallel to <see cref="Rows"/>; null = default.</summary>
    public List<List<string?>> Colors { get; set; } = new();

    public int TotalRows { get; set; }
    public bool Truncated { get; set; }

    /// <summary>First data row shown (1-based) on this table card.</summary>
    public int StartRow { get; set; } = 1;

    /// <summary>Number of data rows actually shown by this table card (excludes the totals row).</summary>
    public int DisplayedDataRows { get; set; }

    /// <summary>Total number of data rows in the table (excludes the totals row).</summary>
    public int DataRowCount { get; set; }

    /// <summary>Resolved custom layout grid when the table card uses a ReportTableLayout.</summary>
    public TableLayoutResolved? Layout { get; set; }
    public List<string> Warnings { get; set; } = new();
}

/// <summary>Resolves every card on a canvas to display data.</summary>
public sealed class DashboardEvaluator
{
    private readonly ReportStore _store;
    private readonly ParameterOptionsResolver? _parameterOptions;
    private readonly string? _cacheScope;
    private readonly MetricEngine _metrics;
    private readonly TableEngine _tables;

    public DashboardEvaluator(ReportStore store, MetricEngine metrics, TableEngine tables,
        ParameterOptionsResolver? parameterOptions = null, string? cacheScope = null)
    {
        _store = store;
        _metrics = metrics;
        _tables = tables;
        _parameterOptions = parameterOptions;
        _cacheScope = cacheScope;
    }

    public Dictionary<string, DashboardCardData> Evaluate(DashboardDefinition dashboard, DashboardCanvas canvas,
        DuckDbSession db, IReadOnlyCollection<string>? onlyCardIds = null, bool bypassCache = false,
        DashboardCrossFilter? crossFilter = null)
    {
        // Parameter input cards provide defaults for keys the dashboard does not set yet, so a
        // dashboard with {{p:x}} placeholders works before the user touches any input.
        var project = dashboard.Project;
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in dashboard.Params ?? new Dictionary<string, string>())
            merged[pair.Key] = pair.Value;
        foreach (var card in (canvas.Cards ?? new List<DashboardCard>())
                     .Where(c => string.Equals(c.Type, "param", StringComparison.OrdinalIgnoreCase)))
        {
            var key = (card.ParamName ?? "").Trim();
            if (key.Length == 0 || merged.ContainsKey(key)) continue;
            var value = (card.ParamDefault ?? "").Trim();
            if (value.Length == 0)
            {
                var definition = _store.ProjectParameters(project)
                    .FirstOrDefault(parameter =>
                        string.Equals(parameter.Name, key, StringComparison.OrdinalIgnoreCase));
                var input = definition is null ? card.ParamInput : ParamInputFor(definition.Type);
                var selectInput = string.Equals((input ?? "").Trim(), "select", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals((definition?.Type ?? "").Trim(), "enum", StringComparison.OrdinalIgnoreCase);
                if (selectInput)
                    value = string.IsNullOrWhiteSpace(definition?.DefaultValue)
                        ? SqlText.AllValue
                        : definition!.DefaultValue!.Trim();
                else if (!string.IsNullOrWhiteSpace(definition?.DefaultValue))
                    value = definition!.DefaultValue!.Trim();
            }
            merged[key] = value;
        }
        // Resolve relative date defaults/inputs (今天 / 前7天 / 前2时 ...) once so cache keys,
        // parameter cards and every dependent card see the same concrete timestamp.
        var now = DateTime.Now;
        var periodCycle = _store.PeriodCycle(project);
        var projectParameters = _store.ProjectParameters(project);
        foreach (var key in merged.Keys.ToList())
        {
            var definition = projectParameters.FirstOrDefault(parameter =>
                string.Equals(parameter.Name, key, StringComparison.OrdinalIgnoreCase));
            if (definition is not null)
                merged[key] = ReportStore.ResolveDateParameter(definition, merged[key], now, periodCycle);
        }
        var parameters = merged.Count == 0 ? null : merged;
        var result = new Dictionary<string, DashboardCardData>(StringComparer.OrdinalIgnoreCase);
        foreach (var card in canvas.Cards ?? new List<DashboardCard>())
        {
            if (onlyCardIds is { Count: > 0 } && !onlyCardIds.Contains(card.Id)) continue;

            // The cross filter changes the result, so it must be part of the cache key — otherwise
            // a filtered result would be served for another selection (or for no selection).
            var cacheKey = DashboardCardCache.Key(_cacheScope, card, parameters) +
                           (crossFilter is null
                               ? ""
                               : $"|xf:{crossFilter.CardId}|{crossFilter.Field}|{string.Join(",", crossFilter.Values)}");
            if (!bypassCache && DashboardCardCache.TryGet(cacheKey, out var cached))
            {
                result[card.Id] = cached;
                continue;
            }

            var data = EvaluateCard(card, parameters, db, project, crossFilter);
            result[card.Id] = data;
            if (data.Error is null) DashboardCardCache.Set(cacheKey, data);
        }
        return result;
    }

    private DashboardCardData EvaluateCard(DashboardCard card, IReadOnlyDictionary<string, string>? parameters,
        DuckDbSession db, string dashboardProject, DashboardCrossFilter? crossFilter = null)
    {
        // The card the user clicked keeps its full data so the selection stays visible.
        if (crossFilter is not null && string.Equals(crossFilter.CardId, card.Id, StringComparison.Ordinal))
            crossFilter = null;
        var data = new DashboardCardData { CardId = card.Id };
        try
        {
            switch ((card.Type ?? "metric").ToLowerInvariant())
            {
                case "metric":
                    data.Metric = EvaluateMetric(card, parameters, db, requireSeries: false, crossFilter);
                    break;
                case "chart":
                    if (IsHeatmapChart(card.ChartType))
                    {
                        data.Metric = EvaluateHeatmap(card, parameters, db, out var tableInfo, crossFilter);
                        data.Table = tableInfo;
                    }
                    else if (IsPointChart(card.ChartType))
                    {
                        data.Metric = EvaluatePoints(card, parameters, db, out var tableInfo);
                        data.Table = tableInfo;
                    }
                    else if (UsesTableData(card))
                    {
                        data.Metric = EvaluateSeriesFromTable(card, parameters, db, out var tableInfo, crossFilter);
                        data.Table = tableInfo;
                    }
                    else
                    {
                        data.Metric = EvaluateMetric(card, parameters, db, requireSeries: true, crossFilter);
                    }
                    break;
                case "table":
                    data.Table = EvaluateTable(card, parameters, db, crossFilter);
                    break;
                case "text":
                    data.Placeholders = EvaluatePlaceholders(card, parameters, db);
                    break;
                case "param":
                    var key = (card.ParamName ?? "").Trim();
                    var definition = key.Length == 0
                        ? null
                        : _store.ProjectParameters(dashboardProject)
                            .FirstOrDefault(parameter =>
                                string.Equals(parameter.Name, key, StringComparison.OrdinalIgnoreCase));
                    data.ParamInput = definition is null ? card.ParamInput : ParamInputFor(definition.Type);
                    var isEnum = definition is not null &&
                                 string.Equals(definition.Type, "enum", StringComparison.OrdinalIgnoreCase);
                    var selectInput = string.Equals(data.ParamInput, "select", StringComparison.OrdinalIgnoreCase);
                    var options = definition?.Options ?? card.ParamOptions ?? new List<string>();
                    if (definition is not null && _parameterOptions is not null &&
                        string.Equals(definition.OptionsSource, "datasource", StringComparison.OrdinalIgnoreCase))
                    {
                        try { options = _parameterOptions.Resolve(definition, parameters); }
                        catch { /* keep the manual list when the datasource cannot be read */ }
                    }
                    if (isEnum || selectInput)
                    {
                        var withAll = new List<string> { SqlText.AllValue };
                        withAll.AddRange(options.Where(option =>
                            !string.Equals(option, SqlText.AllValue, StringComparison.OrdinalIgnoreCase)));
                        options = withAll;
                    }
                    data.ParamOptions = options;
                    var fallback = !string.IsNullOrWhiteSpace(card.ParamDefault)
                        ? card.ParamDefault!
                        : (!string.IsNullOrWhiteSpace(definition?.DefaultValue) ? definition!.DefaultValue! : "");
                    if (string.IsNullOrWhiteSpace(fallback) && (isEnum || selectInput)) fallback = SqlText.AllValue;
                    fallback = ReportStore.ResolveDateParameter(definition, fallback, null, _store.PeriodCycle(dashboardProject));
                    data.ParamValue = key.Length == 0
                        ? fallback
                        : (parameters is not null && parameters.TryGetValue(key, out var value)
                            ? ReportStore.ResolveDateParameter(definition, value, null, _store.PeriodCycle(dashboardProject))
                            : fallback);
                    data.ParamMultiple = definition?.Multiple ?? false;
                    data.ParamValues = SqlText.MultiValues(data.ParamValue).ToList();
                    break;
            }
        }
        catch (Exception ex)
        {
            data.Error = ex.Message;
        }
        return data;
    }

    private DashboardMetricData EvaluateMetric(DashboardCard card, IReadOnlyDictionary<string, string>? parameters,
        DuckDbSession db, bool requireSeries, DashboardCrossFilter? crossFilter = null)
    {
        var metricIds = ResolveMetricIds(card);
        if (metricIds.Count == 0) throw new InvalidOperationException("未选择度量值。");
        if (metricIds.Count == 1)
            return EvaluateSingleMetric(card, ResolveMetric(metricIds[0]), parameters, db, requireSeries, crossFilter);

        if (!requireSeries)
            throw new InvalidOperationException("标量卡片只能绑定一个度量值。");

        var evaluated = new List<(MetricDefinition Metric, DashboardMetricData Data)>();
        foreach (var id in metricIds)
        {
            var metric = ResolveMetric(id);
            evaluated.Add((metric, EvaluateSingleMetric(card, metric, parameters, db, true, crossFilter)));
        }
        return CombineMetricSeries(evaluated);
    }

    private static List<string> ResolveMetricIds(DashboardCard card)
    {
        var ids = (card.MetricIds ?? new List<string>())
            .Select(id => (id ?? "").Trim())
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();
        if (ids.Count == 0 && !string.IsNullOrWhiteSpace(card.MetricId))
            ids.Add(card.MetricId!.Trim());
        return ids;
    }

    private MetricDefinition ResolveMetric(string id)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0) throw new InvalidOperationException("未选择度量值。");
        return _store.Metrics.FirstOrDefault(m =>
                   string.Equals(m.Id, key, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(m.Name, key, StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException($"度量值不存在：{key}");
    }

    private DashboardMetricData EvaluateSingleMetric(DashboardCard card, MetricDefinition metric,
        IReadOnlyDictionary<string, string>? parameters, DuckDbSession db, bool requireSeries,
        DashboardCrossFilter? crossFilter = null)
    {
        // A scalar card can still react to a pick made on another card when it declares which
        // column the cross-filter targets.
        var metricForCard = metric;
        if (crossFilter is not null &&
            !string.IsNullOrWhiteSpace(card.FilterColumn) &&
            string.Equals(card.FilterColumn.Trim(), crossFilter.Field, StringComparison.OrdinalIgnoreCase) &&
            !metric.IsDerived && !metric.IsSql)
        {
            metricForCard = new MetricDefinition
            {
                Id = metric.Id,
                Name = metric.Name,
                Project = metric.Project,
                Description = metric.Description,
                SourceId = metric.SourceId,
                SourceIds = metric.SourceIds,
                Field = metric.Field,
                Agg = metric.Agg,
                GroupBy = metric.GroupBy,
                OrderBy = metric.OrderBy,
                Descending = metric.Descending,
                Format = metric.Format,
                Unit = metric.Unit,
                Filters = (metric.Filters ?? new List<FilterDefinition>())
                    .Concat(new[]
                    {
                        crossFilter.Values.Count == 1
                            ? new FilterDefinition { Field = crossFilter.Field, Operator = "=", Value = crossFilter.Values[0] }
                            : new FilterDefinition
                            {
                                Field = crossFilter.Field,
                                Operator = "in",
                                Value = string.Join(",", crossFilter.Values)
                            }
                    })
                    .ToList()
            };
        }

        var result = _metrics.EvaluateDefinition(metricForCard, db, parameters);
        var format = string.IsNullOrWhiteSpace(card.Format) ? metric.Format : card.Format.Trim();

        if (requireSeries && !result.IsSeries)
            throw new InvalidOperationException($"度量值「{metric.Name}」不是序列类型，请为它设置分组字段。");
        if (!requireSeries && result.IsSeries)
            throw new InvalidOperationException($"度量值「{metric.Name}」是序列类型，请改用图表卡片。");

        var data = new DashboardMetricData
        {
            IsSeries = result.IsSeries,
            Unit = metric.Unit,
            Display = result.IsSeries ? null : (string.IsNullOrWhiteSpace(format)
                ? result.Display
                : ValueFormatter.Format(result.Value, format)),
            Value = result.IsSeries || result.Value is null
                ? null
                : Convert.ToDouble(result.Value, System.Globalization.CultureInfo.InvariantCulture)
        };

        if (result.IsSeries && result.Series is not null)
        {
            data.CategoryField = metric.GroupBy;
            var categories = result.Series.Categories.ToList();
            var values = result.Series.Values.ToList();

            // A cross filter on the grouping field narrows the series to the picked category.
            if (crossFilter is not null &&
                !string.IsNullOrWhiteSpace(metric.GroupBy) &&
                string.Equals(metric.GroupBy.Trim(), crossFilter.Field, StringComparison.OrdinalIgnoreCase))
            {
                var keep = Enumerable.Range(0, categories.Count)
                    .Where(index => crossFilter.Matches(categories[index]))
                    .ToList();
                categories = keep.Select(index => categories[index]).ToList();
                values = keep.Select(index => values[index]).ToList();
            }

            data.Categories = categories;
            data.Values = values;
            var labelFormat = string.IsNullOrWhiteSpace(format) ? "#,##0.##" : format;
            data.ValueLabels = data.Values.Select(v => ValueFormatter.Format(v, labelFormat)).ToList();
        }
        return data;
    }

    private static DashboardMetricData CombineMetricSeries(
        List<(MetricDefinition Metric, DashboardMetricData Data)> evaluated)
    {
        var categories = new List<string>();
        var categorySeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in evaluated)
        {
            foreach (var category in item.Data.Categories)
            {
                if (categorySeen.Add(category)) categories.Add(category);
            }
        }

        var series = new List<DashboardSeriesData>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in evaluated)
        {
            var name = UniqueSeriesName(item.Metric.Name, item.Metric.Id, usedNames);
            var byCategory = new Dictionary<string, (double Value, string Label)>(StringComparer.Ordinal);
            for (var i = 0; i < item.Data.Categories.Count && i < item.Data.Values.Count; i++)
            {
                byCategory[item.Data.Categories[i]] =
                    (item.Data.Values[i], i < item.Data.ValueLabels.Count ? item.Data.ValueLabels[i] : "");
            }

            var values = new List<double>(categories.Count);
            var labels = new List<string>(categories.Count);
            foreach (var category in categories)
            {
                if (byCategory.TryGetValue(category, out var point))
                {
                    values.Add(point.Value);
                    labels.Add(point.Label);
                }
                else
                {
                    values.Add(0);
                    labels.Add("");
                }
            }
            series.Add(new DashboardSeriesData { Name = name, Values = values, ValueLabels = labels });
        }

        var first = evaluated[0].Data;
        var units = evaluated
            .Select(item => (item.Metric.Unit ?? "").Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return new DashboardMetricData
        {
            IsSeries = true,
            Unit = units.Count == 1 && units[0].Length > 0 ? units[0] : null,
            Categories = categories,
            Values = series.Count > 0 ? series[0].Values.ToList() : new List<double>(),
            ValueLabels = series.Count > 0 ? series[0].ValueLabels.ToList() : new List<string>(),
            Series = series,
            CategoryField = first.CategoryField,
            XAxis = first.XAxis,
            YAxis = string.Join(" / ", series.Select(item => item.Name)),
        };
    }

    private static string UniqueSeriesName(string? name, string? fallbackId, HashSet<string> used)
    {
        var baseName = !string.IsNullOrWhiteSpace(name)
            ? name.Trim()
            : (!string.IsNullOrWhiteSpace(fallbackId) ? fallbackId!.Trim() : "系列");
        if (used.Add(baseName)) return baseName;
        for (var i = 2; ; i++)
        {
            var candidate = $"{baseName} ({i})";
            if (used.Add(candidate)) return candidate;
        }
    }

    /// <summary>Maps a project parameter type to the dashboard input control.</summary>
    private static string ParamInputFor(string? type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        "number" => "number",
        "bool" => "bool",
        "date" => "date",
        "enum" => "select",
        _ => "text"
    };

    /// <summary>
    /// Narrows a table to the category picked on another card. The summary row is dropped because
    /// its totals would no longer match the filtered detail rows.
    /// </summary>
    private static void ApplyCrossFilter(TableData table, DashboardCrossFilter? crossFilter)
    {
        if (crossFilter is null) return;
        var index = table.IndexOf(crossFilter.Field);
        if (index < 0) return;

        var summary = table.SummaryRowIndex;
        var filtered = new List<object?[]>();
        for (var row = 0; row < table.Rows.Count; row++)
        {
            if (row == summary) continue;
            var cell = index < table.Rows[row].Length ? table.Rows[row][index] : null;
            var text = Convert.ToString(cell, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            if (crossFilter.Matches(text)) filtered.Add(table.Rows[row]);
        }

        table.Rows = filtered;
        table.SummaryRowIndex = -1;
    }

    private static bool IsPointChart(string? chartType) =>
        (chartType ?? "").Trim().ToLowerInvariant() is "scatter" or "bubble";

    /// <summary>A bar / line / pie card is table-driven when it points at a table and no longer at a metric.</summary>
    private static bool UsesTableData(DashboardCard card) =>
        !string.IsNullOrWhiteSpace(card.TableId) &&
        (!HasMetricBinding(card) ||
         !string.IsNullOrWhiteSpace(card.CategoryColumn) ||
         !string.IsNullOrWhiteSpace(card.ValueColumn) ||
         (card.ValueColumns?.Any(column => !string.IsNullOrWhiteSpace(column)) ?? false));

    private static bool HasMetricBinding(DashboardCard card) =>
        !string.IsNullOrWhiteSpace(card.MetricId) ||
        (card.MetricIds?.Any(id => !string.IsNullOrWhiteSpace(id)) ?? false);

    private static bool IsHeatmapChart(string? chartType) =>
        string.Equals((chartType ?? "").Trim(), "heatmap", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Heatmap: three columns of a table — X label, Y (row) label and the value. Rows sharing the
    /// same X/Y pair are summed, and every cell of the grid is emitted so gaps stay visible.
    /// </summary>
    private DashboardMetricData EvaluateHeatmap(DashboardCard card, IReadOnlyDictionary<string, string>? parameters,
        DuckDbSession db, out DashboardTableData tableInfo, DashboardCrossFilter? crossFilter = null)
    {
        var id = (card.TableId ?? "").Trim();
        if (id.Length == 0) throw new InvalidOperationException("热力图需要选择一个数据表格。");

        var definition = _store.Tables.FirstOrDefault(t =>
            string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Name, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"表格不存在：{id}");

        var table = _tables.Build(definition, db, parameters);
        ApplyCrossFilter(table, crossFilter);
        tableInfo = new DashboardTableData
        {
            Columns = table.Columns.Select(column => column.Name).ToList(),
            TotalRows = table.Rows.Count
        };

        var numeric = new List<int>();
        var text = new List<int>();
        for (var i = 0; i < table.Columns.Count; i++)
        {
            if (string.Equals(table.Columns[i].Type, "Number", StringComparison.OrdinalIgnoreCase)) numeric.Add(i);
            else text.Add(i);
        }

        var xIndex = ColumnIndex(table, card.CategoryColumn);
        if (xIndex < 0) xIndex = text.FirstOrDefault(-1);
        if (xIndex < 0) xIndex = 0;

        var yIndex = ColumnIndex(table, card.SeriesColumn);
        if (yIndex < 0) yIndex = text.FirstOrDefault(index => index != xIndex, -1);
        if (yIndex < 0)
            throw new InvalidOperationException(
                $"表格「{definition.Name}」没有第二个文本列可用于热力图的行：请先在卡片属性里指定「行 / 系列列」。");

        var valueIndex = ColumnIndex(table, card.ValueColumn);
        if (valueIndex < 0) valueIndex = numeric.FirstOrDefault(index => index != xIndex && index != yIndex, -1);
        if (valueIndex < 0)
            throw new InvalidOperationException($"表格「{definition.Name}」没有可用的数值列，热力图无法绘制。");

        var format = !string.IsNullOrWhiteSpace(card.Format)
            ? card.Format!.Trim()
            : (string.IsNullOrWhiteSpace(table.Columns[valueIndex].Format) ? "#,##0.##" : table.Columns[valueIndex].Format!);

        var xLabels = new List<string>();
        var yLabels = new List<string>();
        var totals = new Dictionary<(int X, int Y), double>();

        for (var row = 0; row < table.Rows.Count; row++)
        {
            if (row == table.SummaryRowIndex) continue;

            var x = Convert.ToString(table.Rows[row].ElementAtOrDefault(xIndex), CultureInfo.InvariantCulture) ?? "";
            var y = Convert.ToString(table.Rows[row].ElementAtOrDefault(yIndex), CultureInfo.InvariantCulture) ?? "";
            if (x.Length == 0 || y.Length == 0) continue;

            var xAt = xLabels.IndexOf(x);
            if (xAt < 0) { xLabels.Add(x); xAt = xLabels.Count - 1; }
            var yAt = yLabels.IndexOf(y);
            if (yAt < 0) { yLabels.Add(y); yAt = yLabels.Count - 1; }

            if (ColorSpec.ToNumber(table.Rows[row].ElementAtOrDefault(valueIndex)) is not { } value) continue;
            totals[(xAt, yAt)] = totals.TryGetValue((xAt, yAt), out var current) ? current + value : value;
        }

        if (xLabels.Count == 0 || yLabels.Count == 0)
            throw new InvalidOperationException($"表格「{definition.Name}」没有可用于热力图的数据行。");

        var cells = new List<DashboardHeatCell>();
        for (var y = 0; y < yLabels.Count; y++)
        {
            for (var x = 0; x < xLabels.Count; x++)
            {
                var value = totals.TryGetValue((x, y), out var cellValue) ? cellValue : 0;
                cells.Add(new DashboardHeatCell
                {
                    X = x,
                    Y = y,
                    Value = value,
                    Label = ValueFormatter.Format(value, format)
                });
            }
        }

        return new DashboardMetricData
        {
            IsSeries = true,
            CategoryField = table.Columns[xIndex].Name,
            Categories = xLabels,
            RowCategories = yLabels,
            Values = cells.Select(cell => cell.Value).ToList(),
            ValueLabels = cells.Select(cell => cell.Label).ToList(),
            HeatCells = cells
        };
    }

    /// <summary>
    /// Bar / line / pie charts can plot one or more table value columns instead of a metric series:
    /// one category column (X / labels) plus one or more numeric columns (Y). Unset columns fall
    /// back to the first text column and the first numeric column.
    /// </summary>
    private DashboardMetricData EvaluateSeriesFromTable(DashboardCard card,
        IReadOnlyDictionary<string, string>? parameters, DuckDbSession db, out DashboardTableData tableInfo,
        DashboardCrossFilter? crossFilter = null)
    {
        var id = (card.TableId ?? "").Trim();
        var definition = _store.Tables.FirstOrDefault(t =>
            string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Name, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"表格不存在：{id}");

        var table = _tables.Build(definition, db, parameters);
        tableInfo = new DashboardTableData
        {
            Columns = table.Columns.Select(column => column.Name).ToList(),
            TotalRows = table.Rows.Count
        };

        var numeric = new List<int>();
        for (var i = 0; i < table.Columns.Count; i++)
        {
            if (string.Equals(table.Columns[i].Type, "Number", StringComparison.OrdinalIgnoreCase))
                numeric.Add(i);
        }

        var categoryIndex = ColumnIndex(table, card.CategoryColumn);
        if (categoryIndex < 0)
        {
            categoryIndex = Enumerable.Range(0, table.Columns.Count)
                .FirstOrDefault(index => !numeric.Contains(index), -1);
        }
        if (categoryIndex < 0) categoryIndex = 0;   // an all-numeric table still needs labels

        var requestedColumns = (card.ValueColumns ?? new List<string>())
            .Select(column => (column ?? "").Trim())
            .Where(column => column.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();
        if (requestedColumns.Count == 0 && !string.IsNullOrWhiteSpace(card.ValueColumn))
            requestedColumns.Add(card.ValueColumn!.Trim());

        var valueIndices = new List<int>();
        foreach (var name in requestedColumns)
        {
            var idx = ColumnIndex(table, name);
            if (idx < 0 || idx == categoryIndex || valueIndices.Contains(idx)) continue;
            if (!string.Equals(table.Columns[idx].Type, "Number", StringComparison.OrdinalIgnoreCase)) continue;
            valueIndices.Add(idx);
        }
        if (valueIndices.Count == 0)
        {
            var auto = numeric.FirstOrDefault(index => index != categoryIndex, -1);
            if (auto >= 0) valueIndices.Add(auto);
        }
        if (valueIndices.Count == 0)
            throw new InvalidOperationException(
                $"表格「{definition.Name}」没有可用的数值列，图表无法绘制（分类列：{table.Columns[categoryIndex].Name}）。");

        var categoryField = table.Columns[categoryIndex].Name;
        const int maxPoints = 200;
        string CategoryAt(object?[] row) => categoryIndex < row.Length
            ? Convert.ToString(row[categoryIndex], System.Globalization.CultureInfo.InvariantCulture) ?? ""
            : "";

        if (valueIndices.Count == 1)
        {
            var valueIndex = valueIndices[0];
            var labelFormat = !string.IsNullOrWhiteSpace(card.Format)
                ? card.Format!.Trim()
                : (string.IsNullOrWhiteSpace(table.Columns[valueIndex].Format)
                    ? "#,##0.##"
                    : table.Columns[valueIndex].Format!);

            var categories = new List<string>();
            var values = new List<double>();
            var labels = new List<string>();
            foreach (var row in table.Rows)
            {
                var value = ToNumber(row, valueIndex);
                if (value is null) continue;

                categories.Add(CategoryAt(row));
                values.Add(value.Value);
                labels.Add(ValueFormatter.Format(value.Value, labelFormat));
                if (values.Count >= maxPoints) break;
            }

            if (values.Count == 0)
                throw new InvalidOperationException($"表格「{definition.Name}」没有可用的数值行，图表无法绘制。");

            return new DashboardMetricData
            {
                IsSeries = true,
                CategoryField = categoryField,
                Categories = categories,
                Values = values,
                ValueLabels = labels,
                XAxis = table.Columns[categoryIndex].Name,
                YAxis = table.Columns[valueIndex].Name
            };
        }

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var series = new List<DashboardSeriesData>();
        var formats = new List<string>();
        foreach (var valueIndex in valueIndices)
        {
            series.Add(new DashboardSeriesData
            {
                Name = UniqueSeriesName(table.Columns[valueIndex].Name, table.Columns[valueIndex].Name, usedNames)
            });
            formats.Add(!string.IsNullOrWhiteSpace(card.Format)
                ? card.Format!.Trim()
                : (string.IsNullOrWhiteSpace(table.Columns[valueIndex].Format)
                    ? "#,##0.##"
                    : table.Columns[valueIndex].Format!));
        }

        var multiCategories = new List<string>();
        foreach (var row in table.Rows)
        {
            var rowValues = new List<double?>(valueIndices.Count);
            var hasValue = false;
            foreach (var valueIndex in valueIndices)
            {
                var value = ToNumber(row, valueIndex);
                rowValues.Add(value);
                if (value is not null) hasValue = true;
            }
            if (!hasValue) continue;

            multiCategories.Add(CategoryAt(row));
            for (var i = 0; i < series.Count; i++)
            {
                var value = rowValues[i];
                if (value is not null)
                {
                    series[i].Values.Add(value.Value);
                    series[i].ValueLabels.Add(ValueFormatter.Format(value.Value, formats[i]));
                }
                else
                {
                    series[i].Values.Add(0);
                    series[i].ValueLabels.Add("");
                }
            }
            if (multiCategories.Count >= maxPoints) break;
        }

        if (multiCategories.Count == 0)
            throw new InvalidOperationException($"表格「{definition.Name}」没有可用的数值行，图表无法绘制。");

        return new DashboardMetricData
        {
            IsSeries = true,
            CategoryField = categoryField,
            Categories = multiCategories,
            Series = series,
            Values = series[0].Values.ToList(),
            ValueLabels = series[0].ValueLabels.ToList(),
            XAxis = table.Columns[categoryIndex].Name,
            YAxis = string.Join(" / ", series.Select(item => item.Name))
        };
    }

    /// <summary>Resolves each text placeholder to a display string; failures render as a dash.</summary>
    private Dictionary<string, string> EvaluatePlaceholders(DashboardCard card,
        IReadOnlyDictionary<string, string>? parameters, DuckDbSession db)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var placeholder in card.Placeholders ?? new List<DashboardTextPlaceholder>())
        {
            var key = (placeholder.Key ?? "").Trim();
            if (key.Length == 0) continue;

            var id = (placeholder.MetricId ?? "").Trim();
            if (id.Length == 0)
            {
                map[key] = "—";
                continue;
            }

            try
            {
                var metric = _store.Metrics.FirstOrDefault(m =>
                    string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.Name, id, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"度量值不存在：{id}");

                var result = _metrics.EvaluateDefinition(metric, db, parameters);
                if (result.IsSeries)
                    throw new InvalidOperationException($"度量值「{metric.Name}」是序列类型，文本占位符只能使用标量度量值。");

                var format = !string.IsNullOrWhiteSpace(placeholder.Format)
                    ? placeholder.Format!.Trim()
                    : (string.IsNullOrWhiteSpace(card.Format) ? metric.Format : card.Format.Trim());
                var display = result.Value is null
                    ? "—"
                    : (string.IsNullOrWhiteSpace(format)
                        ? result.Display
                        : ValueFormatter.Format(result.Value, format));

                map[key] = (placeholder.Prefix ?? "") + display + (placeholder.Suffix ?? "");
            }
            catch
            {
                map[key] = "—";
            }
        }
        return map;
    }

    /// <summary>Scatter / bubble charts read x, y (and size) points from a table.</summary>
    private DashboardMetricData EvaluatePoints(DashboardCard card, IReadOnlyDictionary<string, string>? parameters,
        DuckDbSession db, out DashboardTableData tableInfo)
    {
        var id = (card.TableId ?? "").Trim();
        if (id.Length == 0)
            throw new InvalidOperationException("散点图 / 气泡图需要选择一个表格作为数据源。");

        var definition = _store.Tables.FirstOrDefault(t =>
            string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Name, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"表格不存在：{id}");

        var table = _tables.Build(definition, db, parameters);

        tableInfo = new DashboardTableData
        {
            Columns = table.Columns.Select(c => c.Name).ToList(),
            TotalRows = table.Rows.Count
        };

        var numeric = new List<int>();
        for (var i = 0; i < table.Columns.Count; i++)
        {
            if (string.Equals(table.Columns[i].Type, "Number", StringComparison.OrdinalIgnoreCase))
                numeric.Add(i);
        }

        var xIndex = ColumnIndex(table, card.XColumn);
        if (xIndex < 0) xIndex = numeric.Count > 0 ? numeric[0] : -1;

        var yIndex = ColumnIndex(table, card.YColumn);
        if (yIndex < 0) yIndex = numeric.FirstOrDefault(i => i != xIndex, -1);

        if (xIndex < 0 || yIndex < 0 || xIndex == yIndex)
            throw new InvalidOperationException("表格至少需要两个数值列才能绘制散点图 / 气泡图。");

        var bubble = (card.ChartType ?? "").Trim().ToLowerInvariant() == "bubble";
        var sizeIndex = bubble ? ColumnIndex(table, card.SizeColumn) : -1;
        if (bubble && sizeIndex < 0)
            sizeIndex = numeric.FirstOrDefault(i => i != xIndex && i != yIndex, -1);

        var labelIndex = ColumnIndex(table, card.LabelColumn);
        if (labelIndex < 0)
        {
            labelIndex = Enumerable.Range(0, table.Columns.Count)
                .FirstOrDefault(i => !numeric.Contains(i), -1);
        }

        var labelFormat = string.IsNullOrWhiteSpace(card.Format) ? "#,##0.##" : card.Format!.Trim();
        const int maxPoints = 600;
        var points = new List<DashboardPointData>();
        foreach (var row in table.Rows)
        {
            var x = ToNumber(row, xIndex);
            var y = ToNumber(row, yIndex);
            if (x is null || y is null) continue;

            var label = labelIndex >= 0
                ? Convert.ToString(row[labelIndex], System.Globalization.CultureInfo.InvariantCulture) ?? ""
                : "";
            var size = sizeIndex >= 0 ? ToNumber(row, sizeIndex) ?? 0 : 0;
            points.Add(new DashboardPointData
            {
                Label = label.Length > 0 ? label : $"#{points.Count + 1}",
                X = x.Value,
                Y = y.Value,
                Size = Math.Max(size, 0)
            });
            if (points.Count >= maxPoints) break;
        }

        var data = new DashboardMetricData
        {
            IsSeries = true,
            XAxis = table.Columns[xIndex].Name,
            YAxis = table.Columns[yIndex].Name,
            SizeAxis = sizeIndex >= 0 ? table.Columns[sizeIndex].Name : null,
            Points = points,
            Categories = points.Select(p => p.Label).ToList(),
            Values = points.Select(p => p.Y).ToList(),
            ValueLabels = points.Select(p => ValueFormatter.Format(p.Y, labelFormat)).ToList()
        };
        return data;
    }

    private static int ColumnIndex(TableData table, string? column)
    {
        if (string.IsNullOrWhiteSpace(column)) return -1;
        return table.IndexOf(column.Trim());
    }

    private static double? ToNumber(object?[] row, int index)
    {
        if (index < 0 || index >= row.Length) return null;
        var value = row[index];
        if (value is null or DBNull) return null;
        if (value is double number) return double.IsFinite(number) ? number : null;
        if (value is IConvertible)
        {
            try
            {
                var converted = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
                return double.IsFinite(converted) ? converted : null;
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private DashboardTableData EvaluateTable(DashboardCard card, IReadOnlyDictionary<string, string>? parameters,
        DuckDbSession db, DashboardCrossFilter? crossFilter = null)
    {
        var id = (card.TableId ?? "").Trim();
        if (id.Length == 0) throw new InvalidOperationException("未选择表格。");
        var definition = _store.Tables.FirstOrDefault(t =>
            string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Name, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"表格不存在：{id}");

        var table = _tables.Build(definition, db, parameters);
        ApplyCrossFilter(table, crossFilter);
        var maxRows = Math.Clamp(card.MaxRows ?? 20, 1, 200);
        var startRow = Math.Max(1, card.StartRow);
        var (rows, summaryRowIndex) = TableEngine.TakeRowsPreservingSummary(table, maxRows, startRow);
        var dataRowCount = table.Rows.Count - (table.SummaryRowIndex >= 0 ? 1 : 0);
        var displayedDataRows = Math.Max(0, Math.Min(maxRows, dataRowCount - (startRow - 1)));
        TableLayoutResolved? resolvedLayout = null;
        var warnings = table.Warnings.ToList();
        if (!string.IsNullOrWhiteSpace(card.TableLayoutId))
        {
            var layout = _store.TableLayouts.FirstOrDefault(item =>
                string.Equals(item.Id, card.TableLayoutId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, card.TableLayoutId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"表格布局不存在：{card.TableLayoutId}");
            var fullData = table.Rows.Where((_, index) => index != table.SummaryRowIndex).ToList();
            resolvedLayout = new ReportTableLayoutEngine().Resolve(layout, table, rows, summaryRowIndex, fullData, warnings);
        }

        return new DashboardTableData
        {
            Columns = table.Columns.Select(c => c.Name).ToList(),
            Rows = rows.Select(row => row.Select((cell, i) => TableFormatting.FormatCell(table, i, cell)).ToList()).ToList(),
            Widths = table.Columns.Select(column => (definition.Columns ?? new List<TableColumn>())
                .FirstOrDefault(item => item is not null &&
                    string.Equals((item.Name ?? "").Trim(), column.Name, StringComparison.OrdinalIgnoreCase))?.Width).ToList(),
            FreezeColumns = Math.Clamp(card.FreezeColumns, 0, 5),
            Colors = TableCellColors(definition, table, rows),
            SummaryRowIndex = summaryRowIndex,
            SummaryRowBold = table.SummaryRowBold,
            TotalRows = table.Rows.Count,
            Truncated = startRow > 1 || dataRowCount > maxRows,
            StartRow = startRow,
            DisplayedDataRows = displayedDataRows,
            DataRowCount = dataRowCount,
            Layout = resolvedLayout,
            Warnings = warnings.Distinct().ToList()
        };
    }

    /// <summary>
    /// Font colours for a table card, from the column-level presets (the same rules the Word
    /// renderer applies). Ranks are computed over the whole table, not just the displayed rows,
    /// so truncating the card does not change who is in the top three.
    /// </summary>
    private static List<List<string?>> TableCellColors(TableDefinition definition, TableData table,
        List<object?[]> rows)
    {
        var specs = new Dictionary<int, ColorSpec>();
        for (var index = 0; index < table.Columns.Count; index++)
        {
            var column = (definition.Columns ?? new List<TableColumn>()).FirstOrDefault(item =>
                item is not null &&
                string.Equals((item.Name ?? "").Trim(), table.Columns[index].Name, StringComparison.OrdinalIgnoreCase));
            if (column is not null && ColorSpec.FromRule(column.ColorRule) is { } spec) specs[index] = spec;
        }

        if (specs.Count == 0) return new List<List<string?>>();

        var series = new Dictionary<int, List<double>>();
        foreach (var index in specs.Keys)
        {
            var values = new List<double>();
            for (var row = 0; row < table.Rows.Count; row++)
            {
                if (row == table.SummaryRowIndex) continue;
                var cell = index < table.Rows[row].Length ? table.Rows[row][index] : null;
                if (ColorSpec.ToNumber(cell) is { } number) values.Add(number);
            }
            series[index] = values;
        }

        return rows.Select(row => row.Select((cell, index) =>
        {
            if (!specs.TryGetValue(index, out var spec)) return (string?)null;
            return ColorSpec.ToNumber(cell) is { } number ? spec.Resolve(number, series[index]) : null;
        }).ToList()).ToList();
    }
}
