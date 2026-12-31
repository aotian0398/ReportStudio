using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio.Metrics;

public sealed class MetricSnapshotCaptureRequest
{
    public string? Project { get; set; }
    public string? Name { get; set; }
    public DateTime? AsOf { get; set; }
    public string? Note { get; set; }

    /// <summary>Metric ids / names; null or empty = every metric in the project.</summary>
    public List<string>? MetricIds { get; set; }

    public Dictionary<string, string>? Parameters { get; set; }
    public string Source { get; set; } = "manual";
    public string? ScheduleId { get; set; }
    public string? ScheduleName { get; set; }
    public string? RowSecurityRole { get; set; }
    public DateTime? Now { get; set; }
}

/// <summary>
/// Captures a project's metric set (or an explicit subset) with the deterministic metric engine.
/// One failed metric never hides the others: it is stored with its error message and no value.
/// </summary>
public sealed class MetricSnapshotService
{
    private readonly ReportStore _store;
    private readonly MetricEngine _metrics;
    private readonly MetricSnapshotStore _snapshots;

    public MetricSnapshotService(ReportStore store, MetricEngine metrics, MetricSnapshotStore snapshots)
    {
        _store = store;
        _metrics = metrics;
        _snapshots = snapshots;
    }

    public MetricSnapshot Capture(MetricSnapshotCaptureRequest request)
    {
        var project = ProjectDefaults.Normalize(request.Project);
        var now = request.Now ?? DateTime.Now;
        var asOf = (request.AsOf ?? now).Date;

        var names = (request.Name ?? "").Trim();
        if (names.Length > 80) throw new InvalidOperationException("快照名称不能超过 80 个字符。");
        if (string.IsNullOrWhiteSpace(names))
        {
            names = !string.IsNullOrWhiteSpace(request.ScheduleName)
                ? $"{request.ScheduleName.Trim()} · {asOf:yyyy-MM-dd}"
                : $"{asOf:yyyy-MM-dd} 指标快照";
        }
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note is { Length: > 500 }) throw new InvalidOperationException("快照备注不能超过 500 个字符。");

        var projectMetrics = _store.Metrics
            .Where(metric => string.Equals(ProjectDefaults.Normalize(metric.Project), project, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (projectMetrics.Count == 0)
            throw new InvalidOperationException($"项目「{project}」还没有度量值，无法保存快照。");

        var selected = ResolveMetrics(projectMetrics, request.MetricIds);
        if (selected.Count == 0)
            throw new InvalidOperationException("请至少选择一个要保存的度量值。");
        if (selected.Count > 300)
            throw new InvalidOperationException("一份快照最多保存 300 个度量值。");

        // Effective parameters (explicit values + project defaults, resolving relative date defaults
        // against the capture time) are stored with the snapshot so the history is comparable.
        var parameters = _store.EffectiveParameters(project, request.Parameters, now);

        var snapshot = new MetricSnapshot
        {
            Project = project,
            Name = names,
            Note = note,
            AsOf = asOf,
            CreatedAt = now,
            Source = string.Equals(request.Source, "schedule", StringComparison.OrdinalIgnoreCase) ? "schedule" : "manual",
            ScheduleId = string.IsNullOrWhiteSpace(request.ScheduleId) ? null : request.ScheduleId.Trim(),
            ScheduleName = string.IsNullOrWhiteSpace(request.ScheduleName) ? null : request.ScheduleName.Trim(),
            RowSecurityRole = string.IsNullOrWhiteSpace(request.RowSecurityRole) ? null : request.RowSecurityRole.Trim(),
            Params = new Dictionary<string, string>(parameters, StringComparer.OrdinalIgnoreCase)
        };

        using var db = new DuckDbSession();
        foreach (var metric in selected)
        {
            var captured = new MetricSnapshotValue
            {
                MetricId = metric.Id,
                Name = metric.Name,
                Format = metric.Format ?? "",
                Unit = metric.Unit
            };
            try
            {
                var result = _metrics.Evaluate(metric.Id, db, parameters);
                captured.Name = result.Name;
                captured.IsSeries = result.IsSeries || result.Series is not null;
                captured.Value = result.Value;
                captured.Display = result.Display;
                if (result.Series is not null)
                {
                    captured.Series = new MetricSeries
                    {
                        Name = result.Series.Name,
                        Categories = result.Series.Categories.ToList(),
                        Values = result.Series.Values.ToList()
                    };
                }
            }
            catch (Exception ex)
            {
                captured.Error = ex.Message;
            }
            snapshot.Metrics[metric.Id] = captured;
        }

        return _snapshots.Save(snapshot);
    }

    private List<MetricDefinition> ResolveMetrics(List<MetricDefinition> projectMetrics,
        IReadOnlyList<string>? requested)
    {
        if (requested is null || requested.Count == 0) return projectMetrics;

        var selected = new List<MetricDefinition>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in requested)
        {
            var key = (raw ?? "").Trim();
            if (key.Length == 0) continue;
            var metric = projectMetrics.FirstOrDefault(item =>
                             string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)) ??
                         projectMetrics.FirstOrDefault(item =>
                             string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
            if (metric is null)
            {
                var existsElsewhere = _store.Metrics.Any(item =>
                    string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
                throw new InvalidOperationException(existsElsewhere
                    ? $"度量值不属于当前项目：{key}"
                    : $"度量值不存在：{key}");
            }
            if (seen.Add(metric.Id)) selected.Add(metric);
        }
        return selected;
    }
}

/// <summary>Runs one scheduled metric snapshot and updates the schedule's last-run fields.</summary>
public static class MetricSnapshotScheduleRunner
{
    public static MetricSnapshot Run(MetricSnapshotSchedule schedule, MetricSnapshotService service, DateTime now)
    {
        var snapshot = service.Capture(new MetricSnapshotCaptureRequest
        {
            Project = schedule.Project,
            AsOf = now.Date,
            MetricIds = schedule.MetricIds,
            Source = "schedule",
            ScheduleId = schedule.Id,
            ScheduleName = schedule.Name,
            RowSecurityRole = schedule.RowSecurityRole,
            Now = now
        });
        var errors = snapshot.Metrics.Values.Count(value => !string.IsNullOrWhiteSpace(value.Error));
        var succeeded = snapshot.Metrics.Count - errors;
        schedule.LastRunAt = now;
        schedule.LastSnapshotId = snapshot.Id;
        if (succeeded == 0)
        {
            schedule.LastStatus = "failed";
            schedule.LastMessage = $"所有度量值计算失败（{errors} 个），已保存失败记录快照 {snapshot.Id}。";
        }
        else
        {
            schedule.LastStatus = "ok";
            schedule.LastMessage = errors == 0
                ? $"已保存快照「{snapshot.Name}」（{succeeded} 个度量值）。"
                : $"已保存快照「{snapshot.Name}」（成功 {succeeded} 个，失败 {errors} 个）。";
        }
        return snapshot;
    }
}
