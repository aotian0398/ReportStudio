using ReportStudio.Localization;
using ReportStudio.Models;
using ReportStudio.Tenancy;

namespace ReportStudio.Metrics;

public sealed class MetricHistoryPoint
{
    public string SnapshotId { get; set; } = "";
    public string SnapshotName { get; set; } = "";
    public string Source { get; set; } = "manual";
    public DateTime AsOf { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool IsSeries { get; set; }
    public object? Value { get; set; }
    public double? Numeric { get; set; }
    public string Display { get; set; } = "";
    public double? Delta { get; set; }
    public double? DeltaPct { get; set; }
    public string? Error { get; set; }
}

public sealed class MetricHistoryChange
{
    public string FromSnapshotId { get; set; } = "";
    public string FromSnapshotName { get; set; } = "";
    public DateTime FromAsOf { get; set; }
    public string ToSnapshotId { get; set; } = "";
    public string ToSnapshotName { get; set; } = "";
    public DateTime ToAsOf { get; set; }
    public double Delta { get; set; }
    public double? DeltaPct { get; set; }
}

public sealed class MetricHistorySummary
{
    public int ValidPoints { get; set; }
    public string? FirstSnapshotId { get; set; }
    public string? FirstSnapshotName { get; set; }
    public DateTime? FirstAsOf { get; set; }
    public double? FirstValue { get; set; }
    public string? LastSnapshotId { get; set; }
    public string? LastSnapshotName { get; set; }
    public DateTime? LastAsOf { get; set; }
    public double? LastValue { get; set; }
    public double? Delta { get; set; }
    public double? DeltaPct { get; set; }
    public double? MinValue { get; set; }
    public string? MinSnapshotName { get; set; }
    public DateTime? MinAsOf { get; set; }
    public double? MaxValue { get; set; }
    public string? MaxSnapshotName { get; set; }
    public DateTime? MaxAsOf { get; set; }
    public double? Average { get; set; }
    public int UpCount { get; set; }
    public int DownCount { get; set; }
    public int FlatCount { get; set; }
    public int LongestUp { get; set; }
    public int LongestDown { get; set; }
    public MetricHistoryChange? MaxRise { get; set; }
    public MetricHistoryChange? MaxDrop { get; set; }

    /// <summary>Linear-regression slope in metric units per 30 days (needs >= 3 numeric points on distinct dates).</summary>
    public double? SlopePer30Days { get; set; }
    public double? R2 { get; set; }

    /// <summary>up | down | flat | insufficient</summary>
    public string TrendDirection { get; set; } = "insufficient";
}

public sealed class MetricHistorySeriesCategory
{
    public string Category { get; set; } = "";
    public int PointCount { get; set; }
    public int MissingCount { get; set; }
    public double? FirstValue { get; set; }
    public string? FirstSnapshotName { get; set; }
    public DateTime? FirstAsOf { get; set; }
    public double? LastValue { get; set; }
    public string? LastSnapshotName { get; set; }
    public DateTime? LastAsOf { get; set; }
    public double? Delta { get; set; }
    public double? DeltaPct { get; set; }
}

public sealed class MetricHistoryParamVariation
{
    public string Name { get; set; } = "";
    public List<string> Values { get; set; } = new();
}

public sealed class MetricHistoryQuality
{
    public int SnapshotCount { get; set; }
    public int PresentCount { get; set; }
    public int MissingCount { get; set; }
    public int ErrorCount { get; set; }
    public bool ParamChanged { get; set; }
    public List<MetricHistoryParamVariation> ParamVariations { get; set; } = new();
    public List<string> DuplicateDates { get; set; } = new();
    public List<string> CategoryChanges { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

public sealed class MetricHistory
{
    public string MetricId { get; set; } = "";
    public string MetricName { get; set; } = "";
    public string Project { get; set; } = "";
    public bool IsSeries { get; set; }
    public List<MetricHistoryPoint> Points { get; set; } = new();
    public List<MetricHistorySeriesCategory> Series { get; set; } = new();
    public MetricHistorySummary Summary { get; set; } = new();
    public MetricHistoryQuality Quality { get; set; } = new();
}

/// <summary>Loads snapshots for a project / date window and builds deterministic metric histories.</summary>
public sealed class MetricHistoryService
{
    private readonly MetricSnapshotStore _snapshots;

    public MetricHistoryService(MetricSnapshotStore snapshots) => _snapshots = snapshots;

    public IReadOnlyList<MetricHistory> Build(IReadOnlyList<string> metricIds, string? project = null,
        DateTime? from = null, DateTime? to = null, Func<MetricSnapshotEntry, bool>? visible = null,
        int maxSnapshots = 200)
    {
        var limit = Math.Clamp(maxSnapshots, 1, 500);
        var all = _snapshots.List(project, null, from, to).Where(visible ?? (_ => true)).ToList();
        var cache = new Dictionary<string, MetricSnapshot?>(StringComparer.OrdinalIgnoreCase);
        var result = new List<MetricHistory>(metricIds.Count);

        foreach (var raw in metricIds)
        {
            var id = (raw ?? "").Trim();
            var entries = all;
            if (string.IsNullOrWhiteSpace(project))
            {
                // Without an explicit project, compare only snapshots from projects where this metric
                // was captured. That keeps snapshots of unrelated projects out of the missing count
                // and keeps history intact when a project was renamed.
                var projects = all.Where(entry => entry.MetricIds.Any(metric =>
                        string.Equals(metric, id, StringComparison.OrdinalIgnoreCase)))
                    .Select(entry => ProjectDefaults.Normalize(entry.Project))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                entries = all.Where(entry => projects.Contains(ProjectDefaults.Normalize(entry.Project))).ToList();
            }

            var snapshots = new List<MetricSnapshot>();
            foreach (var entry in entries.Take(limit))
            {
                if (!cache.TryGetValue(entry.Id, out var snapshot))
                {
                    snapshot = _snapshots.Get(entry.Id);
                    cache[entry.Id] = snapshot;
                }
                if (snapshot is not null) snapshots.Add(snapshot);
            }
            result.Add(MetricHistoryBuilder.Build(snapshots, id));
        }
        return result;
    }
}

/// <summary>
/// Deterministic history of one metric across metric snapshots. The engine computes every number
/// (deltas, extrema, runs, regression, category changes and data-quality gaps); the AI only
/// interprets these facts and never invents missing points.
/// </summary>
public static class MetricHistoryBuilder
{
    public static MetricHistory Build(IReadOnlyList<MetricSnapshot> snapshots, string metricId)
    {
        var key = (metricId ?? "").Trim();
        var ordered = (snapshots ?? Array.Empty<MetricSnapshot>())
            .Where(snapshot => snapshot is not null)
            .OrderBy(snapshot => snapshot.AsOf.Date)
            .ThenBy(snapshot => snapshot.CreatedAt)
            .ThenBy(snapshot => snapshot.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var history = new MetricHistory
        {
            MetricId = key,
            MetricName = key,
            Project = ordered.LastOrDefault()?.Project ?? "",
            Quality = { SnapshotCount = ordered.Count }
        };

        MetricSnapshotValue? Match(MetricSnapshot snapshot) =>
            snapshot.Metrics.TryGetValue(key, out var value) ? value : null;

        // Prefer the latest captured display name (renames are reflected while the history keeps its id).
        var present = ordered.Where(snapshot => Match(snapshot) is not null).ToList();
        var latestValue = present.Count == 0 ? null : Match(present[^1])!;
        if (latestValue is not null)
        {
            history.MetricName = string.IsNullOrWhiteSpace(latestValue.Name) ? key : latestValue.Name;
            history.Project = present[^1].Project;
            history.IsSeries = present.Any(snapshot =>
            {
                var value = Match(snapshot)!;
                return value.IsSeries || value.Series is not null;
            });
        }

        history.Quality.PresentCount = present.Count;
        history.Quality.MissingCount = ordered.Count - present.Count;

        MetricHistoryPoint? previousNumeric = null;
        foreach (var snapshot in ordered)
        {
            var value = Match(snapshot);
            if (value is null) continue;
            var point = new MetricHistoryPoint
            {
                SnapshotId = snapshot.Id,
                SnapshotName = snapshot.Name,
                Source = snapshot.Source,
                AsOf = snapshot.AsOf.Date,
                CreatedAt = snapshot.CreatedAt,
                IsSeries = value.IsSeries || value.Series is not null,
                Value = value.Value,
                Display = value.Display ?? "",
                Error = string.IsNullOrWhiteSpace(value.Error) ? null : value.Error
            };
            if (point.Error is not null)
            {
                history.Quality.ErrorCount++;
            }
            else if (!point.IsSeries)
            {
                point.Numeric = ToNumeric(value.Value);
                if (point.Numeric is { } numeric && previousNumeric is not null)
                {
                    point.Delta = numeric - previousNumeric.Numeric!.Value;
                    point.DeltaPct = Percent(point.Delta.Value, previousNumeric.Numeric.Value);
                }
                if (point.Numeric is not null) previousNumeric = point;
            }
            history.Points.Add(point);
        }

        history.Summary = Summarize(history.Points);
        if (history.IsSeries) BuildSeries(history, ordered, Match);
        BuildQuality(history, ordered);

        if (history.Quality.SnapshotCount == 0)
            history.Quality.Warnings.Add(Loc.T("没有找到该度量可用的指标快照。"));
        else if (history.Quality.PresentCount == 0)
            history.Quality.Warnings.Add(Loc.T("所选快照中都没有捕获该度量，无法分析它的历史。"));
        else if (history.Quality.ErrorCount > 0)
            history.Quality.Warnings.Add(Loc.T("有 {0} 份快照中该度量计算失败，已从数值统计中排除。", history.Quality.ErrorCount));
        if (history.Quality.MissingCount > 0 && history.Quality.PresentCount > 0)
            history.Quality.Warnings.Add(Loc.T("有 {0} 份快照未捕获该度量。", history.Quality.MissingCount));
        if (history.Quality.ParamChanged)
            history.Quality.Warnings.Add(Loc.T("不同快照使用的参数值不一致，变化可能混入口径差异。"));
        if (history.Quality.DuplicateDates.Count > 0)
            history.Quality.Warnings.Add(Loc.T("存在同一业务日期的多份快照：{0}。趋势统计包含全部快照，请向用户说明。",
            string.Join("、", history.Quality.DuplicateDates)));
        if (history.Quality.CategoryChanges.Count > 0)
            history.Quality.Warnings.Add(Loc.T("序列类别的构成在快照间发生变化，比较分类变化时需注意新增或消失的类别。"));
        if (history.IsSeries)
        {
            if (history.Series.Count == 0)
                history.Quality.Warnings.Add(Loc.T("该序列度量没有可比较的类别数值。"));
            else if (present.Count < 2)
                history.Quality.Warnings.Add(Loc.T("该序列度量只有 1 份有效快照，无法判断类别变化趋势。"));
        }
        else if (history.Quality.PresentCount > history.Quality.ErrorCount)
        {
            if (history.Summary.ValidPoints == 0)
                history.Quality.Warnings.Add(Loc.T("该度量不是数值型，无法计算变化量与趋势，只能读取各快照的显示值。"));
            else if (history.Summary.ValidPoints < 3)
                history.Quality.Warnings.Add(Loc.T("有效数值点少于 3 个，不计算趋势斜率，请勿据此断言长期趋势。"));
        }

        return history;
    }

    private static MetricHistorySummary Summarize(List<MetricHistoryPoint> points)
    {
        var numeric = points
            .Where(point => point.Error is null && !point.IsSeries && point.Numeric is { } value && double.IsFinite(value))
            .ToList();
        var summary = new MetricHistorySummary { ValidPoints = numeric.Count };
        if (numeric.Count == 0) return summary;

        var first = numeric[0];
        var last = numeric[^1];
        summary.FirstSnapshotId = first.SnapshotId;
        summary.FirstSnapshotName = first.SnapshotName;
        summary.FirstAsOf = first.AsOf;
        summary.FirstValue = first.Numeric;
        summary.LastSnapshotId = last.SnapshotId;
        summary.LastSnapshotName = last.SnapshotName;
        summary.LastAsOf = last.AsOf;
        summary.LastValue = last.Numeric;
        summary.Delta = last.Numeric!.Value - first.Numeric!.Value;
        summary.DeltaPct = Percent(summary.Delta.Value, first.Numeric.Value);

        var min = numeric[0];
        var max = numeric[0];
        double sum = 0;
        foreach (var point in numeric)
        {
            sum += point.Numeric!.Value;
            if (point.Numeric.Value < min.Numeric!.Value) min = point;
            if (point.Numeric.Value > max.Numeric!.Value) max = point;
        }
        summary.MinValue = min.Numeric;
        summary.MinSnapshotName = min.SnapshotName;
        summary.MinAsOf = min.AsOf;
        summary.MaxValue = max.Numeric;
        summary.MaxSnapshotName = max.SnapshotName;
        summary.MaxAsOf = max.AsOf;
        summary.Average = sum / numeric.Count;

        MetricHistoryPoint? previous = null;
        var currentUp = 0;
        var currentDown = 0;
        for (var i = 0; i < numeric.Count; i++)
        {
            var current = numeric[i];
            if (previous is not null && current.Delta is { } delta)
            {
                if (delta > 0)
                {
                    summary.UpCount++;
                    currentUp++;
                    currentDown = 0;
                }
                else if (delta < 0)
                {
                    summary.DownCount++;
                    currentDown++;
                    currentUp = 0;
                }
                else
                {
                    summary.FlatCount++;
                    currentUp = 0;
                    currentDown = 0;
                }
                summary.LongestUp = Math.Max(summary.LongestUp, currentUp);
                summary.LongestDown = Math.Max(summary.LongestDown, currentDown);

                var change = Change(previous, current, delta, current.DeltaPct);
                if (delta > 0 && (summary.MaxRise is null || delta > summary.MaxRise.Delta)) summary.MaxRise = change;
                if (delta < 0 && (summary.MaxDrop is null || delta < summary.MaxDrop.Delta)) summary.MaxDrop = change;
            }
            previous = current;
        }

        if (numeric.Count >= 3)
        {
            var origin = numeric[0].AsOf;
            var xs = numeric.Select(point => (point.AsOf - origin).TotalDays).ToList();
            var meanX = xs.Average();
            var meanY = numeric.Average(point => point.Numeric!.Value);
            double sxx = 0, sxy = 0;
            for (var i = 0; i < numeric.Count; i++)
            {
                var dx = xs[i] - meanX;
                sxx += dx * dx;
                sxy += dx * (numeric[i].Numeric!.Value - meanY);
            }
            if (sxx > 1e-12)
            {
                var slope = sxy / sxx;
                var intercept = meanY - slope * meanX;
                double sse = 0, sst = 0;
                for (var i = 0; i < numeric.Count; i++)
                {
                    var predicted = intercept + slope * xs[i];
                    var residual = numeric[i].Numeric!.Value - predicted;
                    sse += residual * residual;
                    var centered = numeric[i].Numeric!.Value - meanY;
                    sst += centered * centered;
                }
                summary.SlopePer30Days = slope * 30;
                summary.R2 = sst <= 1e-18 ? 1 : Math.Clamp(1 - sse / sst, 0, 1);
                summary.TrendDirection = Math.Abs(slope) <= 1e-12 ? "flat" : slope > 0 ? "up" : "down";
            }
        }

        return summary;
    }

    private static void BuildSeries(MetricHistory history, List<MetricSnapshot> ordered, Func<MetricSnapshot, MetricSnapshotValue?> match)
    {
        var seriesSnapshots = new List<(MetricSnapshot Snapshot, MetricSeries Series)>();
        foreach (var snapshot in ordered)
        {
            var value = match(snapshot);
            if (value is null || value.Error is not null || value.Series is null) continue;
            seriesSnapshots.Add((snapshot, value.Series));
        }
        if (seriesSnapshots.Count == 0) return;

        var categories = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, series) in seriesSnapshots)
            for (var i = 0; i < series.Categories.Count; i++)
            {
                var category = series.Categories[i] ?? "";
                if (seen.Add(category)) categories.Add(category);
            }

        foreach (var category in categories)
        {
            var values = new List<(MetricSnapshot Snapshot, double Value)>();
            foreach (var (snapshot, series) in seriesSnapshots)
            {
                for (var i = 0; i < series.Categories.Count; i++)
                {
                    if (!string.Equals(series.Categories[i], category, StringComparison.OrdinalIgnoreCase)) continue;
                    if (i < series.Values.Count && double.IsFinite(series.Values[i]))
                        values.Add((snapshot, series.Values[i]));
                    break;
                }
            }
            if (values.Count == 0) continue;
            var first = values[0];
            var last = values[^1];
            history.Series.Add(new MetricHistorySeriesCategory
            {
                Category = category,
                PointCount = values.Count,
                MissingCount = seriesSnapshots.Count - values.Count,
                FirstValue = first.Value,
                FirstSnapshotName = first.Snapshot.Name,
                FirstAsOf = first.Snapshot.AsOf.Date,
                LastValue = last.Value,
                LastSnapshotName = last.Snapshot.Name,
                LastAsOf = last.Snapshot.AsOf.Date,
                Delta = last.Value - first.Value,
                DeltaPct = Percent(last.Value - first.Value, first.Value)
            });
        }

        // Category-set changes between consecutive series snapshots (added / disappeared).
        var changeCount = 0;
        for (var i = 1; i < seriesSnapshots.Count; i++)
        {
            var previous = seriesSnapshots[i - 1].Series.Categories.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var current = seriesSnapshots[i].Series.Categories.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var date = seriesSnapshots[i].Snapshot.AsOf.ToString("yyyy-MM-dd");
            foreach (var added in current.Where(category => !previous.Contains(category)))
            {
                if (changeCount++ >= 100) break;
                history.Quality.CategoryChanges.Add($"{date}：新增类别「{added}」");
            }
            foreach (var removed in previous.Where(category => !current.Contains(category)))
            {
                if (changeCount++ >= 100) break;
                history.Quality.CategoryChanges.Add($"{date}：类别「{removed}」消失");
            }
        }
    }

    private static void BuildQuality(MetricHistory history, List<MetricSnapshot> ordered)
    {
        // Parameter values: differing parameter sets across snapshots mean the metric scope may differ.
        var parameterValues = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var parameterOrder = new List<string>();
        foreach (var snapshot in ordered)
        {
            foreach (var (name, value) in snapshot.Params)
            {
                if (!parameterValues.TryGetValue(name, out var values))
                {
                    values = new List<string>();
                    parameterValues[name] = values;
                    parameterOrder.Add(name);
                }
                values.Add(value ?? "");
            }
        }
        foreach (var name in parameterOrder)
        {
            var values = parameterValues[name].Distinct(StringComparer.Ordinal).ToList();
            if (values.Count <= 1) continue;
            history.Quality.ParamVariations.Add(new MetricHistoryParamVariation
            {
                Name = name,
                Values = values.OrderBy(value => value, StringComparer.Ordinal).ToList()
            });
        }
        history.Quality.ParamChanged = history.Quality.ParamVariations.Count > 0;

        history.Quality.DuplicateDates = ordered
            .GroupBy(snapshot => snapshot.AsOf.Date)
            .Where(group => group.Count() > 1)
            .OrderBy(group => group.Key)
            .Select(group => group.Key.ToString("yyyy-MM-dd"))
            .ToList();

        if (history.Quality.PresentCount > 0 && history.Quality.ErrorCount < history.Quality.PresentCount)
        {
            var kinds = history.Points
                .Where(point => point.Error is null)
                .Select(point => point.IsSeries)
                .Distinct()
                .Count();
            if (kinds > 1)
                history.Quality.Warnings.Add(Loc.T("该度量在快照间从标量变为序列（或反之），历史变化不可直接比较。"));
        }
    }

    private static MetricHistoryChange Change(MetricHistoryPoint from, MetricHistoryPoint to, double delta, double? pct) => new()
    {
        FromSnapshotId = from.SnapshotId,
        FromSnapshotName = from.SnapshotName,
        FromAsOf = from.AsOf,
        ToSnapshotId = to.SnapshotId,
        ToSnapshotName = to.SnapshotName,
        ToAsOf = to.AsOf,
        Delta = delta,
        DeltaPct = pct
    };

    private static double? Percent(double delta, double previous) =>
        Math.Abs(previous) <= 1e-12 ? null : delta / Math.Abs(previous) * 100;

    /// <summary>Converts scalar results to double; text/date/null values stay non-numeric.</summary>
    public static double? ToNumeric(object? value)
    {
        double result;
        switch (value)
        {
            case null: return null;
            case double d: result = d; break;
            case float f: result = f; break;
            case decimal m: result = (double)m; break;
            case int i: result = i; break;
            case long l: result = l; break;
            case short s: result = s; break;
            case byte b: result = b; break;
            case string text:
                if (!double.TryParse(text, System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out result)) return null;
                break;
            default: return null;
        }
        return double.IsFinite(result) ? result : null;
    }
}
