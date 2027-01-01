using System.Globalization;
using System.Text.RegularExpressions;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Localization;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Schedules;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio.Agent;

// ---------------------------------------------------------------- metric attribution

public sealed class MetricAttributionRequest
{
    public List<string> MetricIds { get; set; } = new();
    public string? Project { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    /// <summary>Optional dimension column for contribution breakdown (base metrics only).</summary>
    public string? Dimension { get; set; }
    public Dictionary<string, string>? CurrentParameters { get; set; }
    public Dictionary<string, string>? PreviousParameters { get; set; }
    public int Limit { get; set; } = 20;
    public int MaxSnapshots { get; set; } = 200;
}

public sealed class MetricAttributionRow
{
    public string Category { get; set; } = "";
    public double Current { get; set; }
    public double Previous { get; set; }
    public double Delta { get; set; }
    public double? ContributionPct { get; set; }
}

public sealed class MetricAttributionItem
{
    public string MetricId { get; set; } = "";
    public string MetricName { get; set; } = "";
    public bool IsSeries { get; set; }
    public MetricHistory? History { get; set; }
    public string? Dimension { get; set; }
    public string? AttributionNote { get; set; }
    public string? Basis { get; set; }
    public Dictionary<string, string>? CurrentParameters { get; set; }
    public Dictionary<string, string>? PreviousParameters { get; set; }
    public double? TotalCurrent { get; set; }
    public double? TotalPrevious { get; set; }
    public double? TotalDelta { get; set; }
    public List<MetricAttributionRow> Rows { get; set; } = new();
}

public sealed class MetricAttributionResult
{
    public DateTime GeneratedAt { get; set; } = DateTime.Now;
    public List<MetricAttributionItem> Metrics { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// Deterministic metric change analysis. Snapshot history is computed by MetricHistoryService;
/// when a dimension is requested for a base metric, the same aggregate + filter definitions are
/// evaluated per dimension value for the current and previous parameter sets, and the change is
/// decomposed into contribution rows. No number is produced by the model.
/// </summary>
public sealed class MetricAttributionService
{
    private readonly ReportStore _store;
    private readonly XlsxService _xlsx;
    private readonly MetricEngine _metrics;
    private readonly MetricSnapshotStore? _snapshots;
    private readonly MetricHistoryService? _history;

    public MetricAttributionService(ReportStore store, XlsxService xlsx, MetricEngine metrics,
        MetricSnapshotStore? snapshots = null)
    {
        _store = store;
        _xlsx = xlsx;
        _metrics = metrics;
        _snapshots = snapshots;
        _history = snapshots is null ? null : new MetricHistoryService(snapshots);
    }

    public MetricAttributionResult Analyze(MetricAttributionRequest request,
        Func<MetricSnapshotEntry, bool>? visible = null)
    {
        var result = new MetricAttributionResult();
        var ids = (request.MetricIds ?? new List<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
        if (ids.Count == 0)
        {
            result.Warnings.Add(Loc.T("请至少指定一个度量值。"));
            return result;
        }

        var project = string.IsNullOrWhiteSpace(request.Project) ? null : ProjectDefaults.Normalize(request.Project);
        foreach (var raw in ids)
        {
            var metric = FindMetric(raw);
            if (metric is null)
            {
                result.Warnings.Add(Loc.T("度量值不存在：{0}", raw));
                continue;
            }
            var item = new MetricAttributionItem
            {
                MetricId = metric.Id,
                MetricName = metric.Name,
                IsSeries = metric.IsSeries
            };
            item.History = _history?.Build(new[] { metric.Id }, project, request.From, request.To,
                visible ?? (_ => true), request.MaxSnapshots).FirstOrDefault();
            result.Metrics.Add(item);

            if (string.IsNullOrWhiteSpace(request.Dimension)) continue;
            try
            {
                AnalyzeDimension(metric, (request.Dimension ?? "").Trim(), request, visible, item);
            }
            catch (Exception ex)
            {
                item.AttributionNote = Loc.T("维度归因失败：{0}", ex.Message);
            }
        }
        return result;
    }

    private void AnalyzeDimension(MetricDefinition metric, string dimension, MetricAttributionRequest request,
        Func<MetricSnapshotEntry, bool>? visible, MetricAttributionItem item)
    {
        if (metric.IsSql)
        {
            item.AttributionNote = Loc.T("SQL 度量不支持按维度自动归因；可改用快照历史或表格/查询分析。");
            return;
        }
        if (metric.IsDerived)
        {
            item.AttributionNote = Loc.T("派生度量不支持按维度自动归因；请对其引用的基础度量分别归因。");
            return;
        }
        if (metric.IsSeries)
        {
            item.AttributionNote = Loc.T("序列度量已按自身分组字段提供分类变化，请查看快照历史中的 series；维度归因仅适用于标量基础度量。");
            return;
        }
        if (string.IsNullOrWhiteSpace(metric.SourceId))
        {
            item.AttributionNote = Loc.T("该度量没有数据源，无法进行维度归因。");
            return;
        }
        var agg = (metric.Agg ?? "sum").Trim().ToLowerInvariant();
        if (agg is not ("sum" or "count" or "countdistinct" or "avg" or "min" or "max"))
        {
            item.AttributionNote = Loc.T("聚合方式 {0} 不支持数值贡献归因。", agg);
            return;
        }
        var source = _store.DataSources.FirstOrDefault(ds =>
            string.Equals(ds.Id, metric.SourceId, StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            item.AttributionNote = Loc.T("度量引用的数据源不存在：{0}", metric.SourceId);
            return;
        }

        // Resolve the two comparison parameter sets. Explicit parameters win; otherwise use the
        // two latest visible metric snapshots for this metric.
        var current = request.CurrentParameters is { Count: > 0 }
            ? new Dictionary<string, string>(request.CurrentParameters, StringComparer.OrdinalIgnoreCase)
            : null;
        var previous = request.PreviousParameters is { Count: > 0 }
            ? new Dictionary<string, string>(request.PreviousParameters, StringComparer.OrdinalIgnoreCase)
            : null;
        string basis;
        if (current is not null && previous is not null)
        {
            basis = "parameters";
        }
        else if (_snapshots is not null)
        {
            var entries = _snapshots.List(ProjectDefaults.Normalize(metric.Project), metric.Id)
                .Where(visible ?? (_ => true))
                .OrderByDescending(entry => entry.AsOf)
                .ThenByDescending(entry => entry.CreatedAt)
                .ToList();
            var loaded = new List<MetricSnapshot>();
            foreach (var entry in entries)
            {
                var snapshot = _snapshots.Get(entry.Id);
                if (snapshot is not null) loaded.Add(snapshot);
                if (loaded.Count == 2) break;
            }
            if (loaded.Count >= 2)
            {
                current ??= new Dictionary<string, string>(loaded[0].Params, StringComparer.OrdinalIgnoreCase);
                previous ??= new Dictionary<string, string>(loaded[1].Params, StringComparer.OrdinalIgnoreCase);
                basis = "metricSnapshots";
            }
            else
            {
                item.AttributionNote ??= Loc.T("缺少对比期参数：请提供 currentParameters 和 previousParameters，或至少保存两份该度量值的指标快照。");
                return;
            }
        }
        else
        {
            item.AttributionNote ??= Loc.T("缺少对比期参数：请提供 currentParameters 和 previousParameters（例如两个报告期的 period 值）。");
            return;
        }
        if (current is null || previous is null)
        {
            item.AttributionNote = Loc.T("缺少当前期或对比期参数，无法计算维度贡献。");
            return;
        }

        item.Dimension = dimension;
        item.Basis = basis;
        item.CurrentParameters = new Dictionary<string, string>(current, StringComparer.OrdinalIgnoreCase);
        item.PreviousParameters = new Dictionary<string, string>(previous, StringComparer.OrdinalIgnoreCase);

        var currentRows = GroupByDimension(metric, source, dimension, current);
        var previousRows = GroupByDimension(metric, source, dimension, previous);
        var categories = currentRows.Keys.Union(previousRows.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        var totalCurrent = currentRows.Values.Sum();
        var totalPrevious = previousRows.Values.Sum();
        var totalDelta = totalCurrent - totalPrevious;
        var rows = new List<MetricAttributionRow>();
        foreach (var category in categories)
        {
            currentRows.TryGetValue(category, out var cur);
            previousRows.TryGetValue(category, out var prev);
            var delta = cur - prev;
            rows.Add(new MetricAttributionRow
            {
                Category = category,
                Current = cur,
                Previous = prev,
                Delta = delta,
                ContributionPct = Math.Abs(totalDelta) < 1e-12 ? null : delta / totalDelta * 100
            });
        }
        rows = rows.OrderByDescending(row => Math.Abs(row.Delta)).ThenByDescending(row => row.Current).ToList();
        var limit = Math.Clamp(request.Limit, 1, 50);
        if (rows.Count > limit)
        {
            var rest = rows.Skip(limit).ToList();
            rows = rows.Take(limit).ToList();
            rows.Add(new MetricAttributionRow
            {
                Category = Loc.T("其他（{0} 项）", rest.Count),
                Current = rest.Sum(row => row.Current),
                Previous = rest.Sum(row => row.Previous),
                Delta = rest.Sum(row => row.Delta),
                ContributionPct = Math.Abs(totalDelta) < 1e-12 ? null : rest.Sum(row => row.Delta) / totalDelta * 100
            });
        }
        item.Rows = rows;
        item.TotalCurrent = totalCurrent;
        item.TotalPrevious = totalPrevious;
        item.TotalDelta = totalDelta;
    }

    private Dictionary<string, double> GroupByDimension(MetricDefinition metric, DataSourceDefinition source,
        string dimension, Dictionary<string, string> parameters)
    {
        var effective = _store.EffectiveParameters(metric.Project, parameters);
        var table = _xlsx.Read(source, effective);
        if (table.IndexOf(dimension) < 0)
            throw new InvalidOperationException(Loc.T("数据源「{0}」中不存在维度字段：{1}", source.Name, dimension));
        var (where, args) = FilterBuilder.Build(metric.Filters, table, effective,
            _store.OptionalParameterNames(metric.Project), _store.ParameterTypes(metric.Project));
        var agg = (metric.Agg ?? "sum").Trim().ToLowerInvariant();
        var field = metric.Field?.Trim();
        if (agg != "count" && string.IsNullOrWhiteSpace(field))
            throw new InvalidOperationException(Loc.T("度量值「{0}」需要指定字段。", metric.Name));
        if (!string.IsNullOrWhiteSpace(field) && table.IndexOf(field) < 0)
            throw new InvalidOperationException(Loc.T("数据源「{0}」中不存在字段「{1}」。", source.Name, field));
        var valueSql = agg switch
        {
            "sum" => $"SUM(CAST({DuckDbSession.Q(field!)} AS DOUBLE))",
            "count" => string.IsNullOrWhiteSpace(field) ? "COUNT(*)" : $"COUNT({DuckDbSession.Q(field!)})",
            "countdistinct" => $"COUNT(DISTINCT {DuckDbSession.Q(field!)})",
            "avg" => $"AVG(CAST({DuckDbSession.Q(field!)} AS DOUBLE))",
            "min" => $"MIN(CAST({DuckDbSession.Q(field!)} AS DOUBLE))",
            "max" => $"MAX(CAST({DuckDbSession.Q(field!)} AS DOUBLE))",
            _ => throw new InvalidOperationException(Loc.T("不支持的聚合方式：{0}", agg))
        };
        using var db = new DuckDbSession();
        var tableName = db.EnsureTable(source.Id, table);
        var sql = $"SELECT COALESCE(CAST({DuckDbSession.Q(dimension)} AS VARCHAR), '') AS grp, " +
                  $"COALESCE({valueSql}, 0) AS val FROM {DuckDbSession.Q(tableName)} {where} " +
                  $"GROUP BY CAST({DuckDbSession.Q(dimension)} AS VARCHAR)";
        var (_, rows) = db.Table(sql, args.ToArray());
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var category = row.Length > 0 && row[0] is not null
                ? Convert.ToString(row[0], CultureInfo.InvariantCulture) ?? ""
                : "";
            var value = row.Length > 1 && row[1] is not null && double.TryParse(
                Convert.ToString(row[1], CultureInfo.InvariantCulture), NumberStyles.Any,
                CultureInfo.InvariantCulture, out var parsed) ? parsed : 0d;
            result[category] = value;
        }
        return result;
    }

    private MetricDefinition? FindMetric(string key) =>
        _store.Metrics.FirstOrDefault(item =>
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)) ??
        _store.Metrics.FirstOrDefault(item =>
            string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
}

// ---------------------------------------------------------------- alert triage

public sealed class AlertTriageItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = "";
    public string MetricId { get; set; } = "";
    public string MetricName { get; set; } = "";
    public string Status { get; set; } = "never";
    public string Severity { get; set; } = "warning";
    public bool Enabled { get; set; }
    public bool Overdue { get; set; }
    public DateTime? NextRunAt { get; set; }
    public DateTime? LastRunAt { get; set; }
    public DateTime? LastNotifiedAt { get; set; }
    public double? LastValue { get; set; }
    public string Operator { get; set; } = ">";
    public double Threshold { get; set; }
    public string? LastMessage { get; set; }
    public string SuggestedAction { get; set; } = "";
}

public sealed class AlertTriageReport
{
    public DateTime GeneratedAt { get; set; } = DateTime.Now;
    public int Total { get; set; }
    public int Firing { get; set; }
    public int Failed { get; set; }
    public int Overdue { get; set; }
    public int NeverRun { get; set; }
    public int Ok { get; set; }
    public List<AlertTriageItem> Items { get; set; } = new();
}

/// <summary>Deterministic alert health summary for the assistant and background inspections.</summary>
public sealed class AlertTriageService
{
    private readonly ReportStore _store;

    public AlertTriageService(ReportStore store) => _store = store;

    public AlertTriageReport Build(DateTime now, string? project = null, bool includeOk = false,
        Func<AlertDefinition, bool>? visible = null)
    {
        var normalizedProject = string.IsNullOrWhiteSpace(project) ? null : ProjectDefaults.Normalize(project);
        var report = new AlertTriageReport { GeneratedAt = now };
        var items = new List<AlertTriageItem>();
        foreach (var alert in _store.Alerts)
        {
            if (visible is not null && !visible(alert)) continue;
            if (normalizedProject is not null &&
                !string.Equals(ProjectDefaults.Normalize(alert.Project), normalizedProject, StringComparison.OrdinalIgnoreCase))
                continue;

            var metric = _store.Metrics.FirstOrDefault(item =>
                string.Equals(item.Id, alert.MetricId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, alert.MetricId, StringComparison.OrdinalIgnoreCase));
            var status = (alert.LastStatus ?? "").Trim().ToLowerInvariant();
            if (status is not ("firing" or "failed" or "ok")) status = alert.LastRunAt is null ? "never" : "ok";
            var next = alert.Enabled
                ? ScheduleClock.NextRun(ScheduleClock.ScheduleTiming.From(alert),
                    alert.LastRunAt ?? alert.UpdatedAt)
                : null;
            var overdue = alert.Enabled && status is not ("firing" or "failed") && next is not null && next <= now;
            var item = new AlertTriageItem
            {
                Id = alert.Id,
                Name = alert.Name,
                Project = alert.Project,
                MetricId = alert.MetricId,
                MetricName = metric?.Name ?? alert.MetricId,
                Status = status,
                Enabled = alert.Enabled,
                Overdue = overdue,
                NextRunAt = next,
                LastRunAt = alert.LastRunAt,
                LastNotifiedAt = alert.LastNotifiedAt,
                LastValue = alert.LastValue,
                Operator = alert.Operator,
                Threshold = alert.Threshold,
                LastMessage = alert.LastMessage,
                Severity = status is "firing" or "failed" ? "critical"
                    : overdue || status == "never" ? "warning" : "ok",
                SuggestedAction = status switch
                {
                    "firing" => Loc.T("优先处理：核对指标当前值、阈值与最新快照变化，确认是否为数据异常或口径变化。"),
                    "failed" => Loc.T("检查度量值、数据源连接与行级安全配置，修复后手动运行一次告警。"),
                    "never" => Loc.T("告警尚未运行过，建议先手动运行验证阈值与通知配置。"),
                    _ when overdue => Loc.T("告警已超过预期执行时间，检查调度服务是否运行以及告警是否启用。"),
                    _ => Loc.T("状态正常，继续按计划监控。")
                }
            };
            items.Add(item);
            report.Total++;
            if (status == "firing") report.Firing++;
            else if (status == "failed") report.Failed++;
            else if (status == "never") report.NeverRun++;
            else report.Ok++;
            if (overdue) report.Overdue++;
        }
        report.Items = items
            .Where(item => includeOk || item.Status != "ok" || item.Overdue)
            .OrderBy(item => item.Status switch
            {
                "firing" => 0,
                "failed" => 1,
                _ when item.Overdue => 2,
                "never" => 3,
                _ => 4
            })
            .ThenByDescending(item => item.LastRunAt)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(100)
            .ToList();
        return report;
    }
}

// ---------------------------------------------------------------- report review

public sealed class ReportReviewRequest
{
    public string? TemplateId { get; set; }
    public string? Project { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
}

public sealed class TemplateReviewItem
{
    public string TemplateId { get; set; } = "";
    public string Name { get; set; } = "";
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public List<TemplateIssue> Issues { get; set; } = new();
}

public sealed class ReportReviewSnapshotEntry
{
    public string Id { get; set; } = "";
    public string PeriodKey { get; set; } = "";
    public DateTime? PeriodStart { get; set; }
    public DateTime? PeriodEnd { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class ReportReviewResult
{
    public DateTime GeneratedAt { get; set; } = DateTime.Now;
    public string? TemplateId { get; set; }
    public string? TemplateName { get; set; }
    public string? Project { get; set; }
    public List<TemplateReviewItem> Templates { get; set; } = new();
    public List<MetricHistory> Metrics { get; set; } = new();
    public AlertTriageReport? Alerts { get; set; }
    public List<ReportReviewSnapshotEntry> RecentSnapshots { get; set; } = new();
    public List<string> Notes { get; set; } = new();
}

/// <summary>
/// Collects deterministic facts for report commentary: template health, metric history and
/// snapshot deltas, alert status, and recent report renders. The model only narrates these facts.
/// </summary>
public sealed class ReportReviewService
{
    private readonly ReportStore _store;
    private readonly IBlobStore _blobs;
    private readonly XlsxService _xlsx;
    private readonly MetricSnapshotStore? _metricSnapshots;
    private readonly SnapshotStore? _snapshots;
    private readonly RowSecurityContext? _security;
    private TemplateDoctor? _doctor;
    private AlertTriageService? _triage;

    public ReportReviewService(ReportStore store, IBlobStore blobs, XlsxService xlsx,
        MetricSnapshotStore? metricSnapshots = null, SnapshotStore? snapshots = null,
        RowSecurityContext? security = null)
    {
        _store = store;
        _blobs = blobs;
        _xlsx = xlsx;
        _metricSnapshots = metricSnapshots;
        _snapshots = snapshots;
        _security = security;
    }

    public ReportReviewResult Review(ReportReviewRequest request)
    {
        var result = new ReportReviewResult { Project = string.IsNullOrWhiteSpace(request.Project) ? null : ProjectDefaults.Normalize(request.Project) };
        var template = FindTemplate(request.TemplateId);
        if (template is not null)
        {
            result.TemplateId = template.Id;
            result.TemplateName = template.Name;
            result.Project ??= ProjectDefaults.Normalize(template.Project);
        }

        _doctor ??= new TemplateDoctor(_store, _xlsx, _blobs);
        var templates = new List<TemplateDefinition>();
        if (template is not null) templates.Add(template);
        else if (result.Project is not null)
            templates.AddRange(_store.Templates.Where(item =>
                string.Equals(ProjectDefaults.Normalize(item.Project), result.Project, StringComparison.OrdinalIgnoreCase)).Take(20));
        var healthByTemplate = new Dictionary<string, TemplateHealthReport>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in templates)
        {
            try
            {
                var health = _doctor.Inspect(item);
                healthByTemplate[item.Id] = health;
                result.Templates.Add(new TemplateReviewItem
                {
                    TemplateId = item.Id,
                    Name = item.Name,
                    ErrorCount = health.ErrorCount,
                    WarningCount = health.WarningCount,
                    Issues = health.Issues.Take(20).ToList()
                });
            }
            catch (Exception ex)
            {
                result.Templates.Add(new TemplateReviewItem
                {
                    TemplateId = item.Id,
                    Name = item.Name,
                    ErrorCount = 1,
                    Issues =
                    {
                        new TemplateIssue
                        {
                            Severity = "error",
                            Code = "inspectFailed",
                            Message = Loc.T("模板检查失败：{0}", ex.Message)
                        }
                    }
                });
            }
        }

        // Metrics referenced by the template (or all project metrics when no template is specified).
        var metricIds = new List<string>();
        if (template is not null && healthByTemplate.TryGetValue(template.Id, out var templateHealth))
        {
            foreach (var tag in templateHealth.Tags.Where(tag => tag.Kind is "metric" or "chart"))
            {
                var metric = FindMetric(tag.Name);
                if (metric is not null && !metricIds.Contains(metric.Id, StringComparer.OrdinalIgnoreCase))
                    metricIds.Add(metric.Id);
            }
            // Also inspect template document text for HTML metric placeholders.
            if (template.Type.Equals("html", StringComparison.OrdinalIgnoreCase) ||
                template.Type.Equals("htm", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var html = System.Text.Encoding.UTF8.GetString(_blobs.ReadAll(BlobArea.Template, template.FileName));
                    foreach (Match match in Regex.Matches(html, @"\{\{\s*metric\.([A-Za-z0-9_-]+)\s*\}\}"))
                    {
                        var metric = FindMetric(match.Groups[1].Value);
                        if (metric is not null && !metricIds.Contains(metric.Id, StringComparer.OrdinalIgnoreCase))
                            metricIds.Add(metric.Id);
                    }
                }
                catch
                {
                    // already reported by the template inspection above
                }
            }
        }
        if (metricIds.Count == 0 && result.Project is not null)
            metricIds.AddRange(_store.Metrics
                .Where(item => string.Equals(ProjectDefaults.Normalize(item.Project), result.Project, StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Id));
        metricIds = metricIds.Take(12).ToList();

        if (metricIds.Count > 0 && _metricSnapshots is not null)
        {
            var history = new MetricHistoryService(_metricSnapshots);
            var visible = new Func<MetricSnapshotEntry, bool>(entry => _security?.CanSeeScope(entry.RowSecurityRole) ?? true);
            result.Metrics = history.Build(metricIds, result.Project, request.From, request.To, visible, 200).ToList();
        }
        else
        {
            result.Notes.Add(Loc.T("没有可用的指标快照历史；请先在指标快照页面保存快照或配置定时快照。"));
        }

        _triage ??= new AlertTriageService(_store);
        result.Alerts = _triage.Build(DateTime.Now, result.Project, false,
            alert => _security?.CanSeeScope(alert.RowSecurityRole) ?? true);

        if (template is not null && _snapshots is not null)
        {
            result.RecentSnapshots = _snapshots.List(template.Id)
                .Where(entry => _security?.CanSeeScope(entry.RowSecurityRole) ?? true)
                .OrderByDescending(entry => entry.CreatedAt)
                .Take(5)
                .Select(entry => new ReportReviewSnapshotEntry
                {
                    Id = entry.Id,
                    PeriodKey = entry.PeriodKey,
                    PeriodStart = entry.PeriodStart,
                    PeriodEnd = entry.PeriodEnd,
                    CreatedAt = entry.CreatedAt
                }).ToList();
        }
        return result;
    }

    private TemplateDefinition? FindTemplate(string? key)
    {
        var text = (key ?? "").Trim();
        if (text.Length == 0) return null;
        return _store.Templates.FirstOrDefault(item =>
                   string.Equals(item.Id, text, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(item.Name, text, StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException(Loc.T("模板不存在：{0}", text));
    }

    private MetricDefinition? FindMetric(string key) =>
        _store.Metrics.FirstOrDefault(item =>
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)) ??
        _store.Metrics.FirstOrDefault(item =>
            string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
}

// ---------------------------------------------------------------- sensitive field scan

public sealed class SensitiveFieldFinding
{
    public string SourceId { get; set; } = "";
    public string SourceName { get; set; } = "";
    public string Project { get; set; } = "";
    public string Field { get; set; } = "";
    public string Type { get; set; } = "";
    public string Category { get; set; } = "";
    public string Severity { get; set; } = "medium";
    public string Reason { get; set; } = "";
    public string Suggestion { get; set; } = "";
    public List<string> MaskedSamples { get; set; } = new();
}

public sealed class SensitiveFieldScanResult
{
    public DateTime GeneratedAt { get; set; } = DateTime.Now;
    public int SourcesScanned { get; set; }
    public int FindingsCount => Findings.Count;
    public List<SensitiveFieldFinding> Findings { get; set; } = new();
    public List<string> Notes { get; set; } = new();
}

/// <summary>
/// Heuristic sensitive-column discovery. It inspects column names/types (and optionally masked
/// sample values) and returns recommendations only; it never alters datasource definitions.
/// </summary>
public sealed class SensitiveFieldScanner
{
    private static readonly (string Category, string Severity, Regex Pattern, string Reason, string Suggestion)[] Rules =
    {
        ("identity", "high", new Regex(@"身份证|证件号|证件号码|idcard|id_card|identity|certno|cert_no", RegexOptions.IgnoreCase),
            "可能包含身份证或证件号码", "建议列为高敏感字段：限制数据源访问角色，必要时按角色配置行级安全或移除列。"),
        ("bank", "high", new Regex(@"银行卡|银行账号|开户行|bankcard|bank_card|cardno|card_no|accountno|account_no", RegexOptions.IgnoreCase),
            "可能包含银行卡号或银行账号", "建议列为高敏感字段：限制访问角色，并在展示前脱敏。"),
        ("credentials", "high", new Regex(@"密码|口令|password|passwd|secret|token|api[_-]?key", RegexOptions.IgnoreCase),
            "可能包含口令或密钥", "不要通过报表读取口令/密钥；建议从数据源移除该列或限制到系统身份。"),
        ("health", "high", new Regex(@"病历|诊断|病史|健康状况|medical|diagnosis|health", RegexOptions.IgnoreCase),
            "可能包含医疗健康信息", "建议按角色限制访问并考虑脱敏。"),
        ("biometric", "high", new Regex(@"指纹|人脸|虹膜|声纹|fingerprint|faceid|face_id|biometric", RegexOptions.IgnoreCase),
            "可能包含生物识别信息", "建议列为高敏感字段并严格限制访问。"),
        ("phone", "medium", new Regex(@"手机|手机号|联系电话|电话号码|mobile|phone|telephone|tel_no", RegexOptions.IgnoreCase),
            "可能包含手机号或电话号码", "建议限制访问角色或在展示时脱敏中间四位。"),
        ("email", "medium", new Regex(@"邮箱|电子邮箱|email|e-mail", RegexOptions.IgnoreCase),
            "可能包含邮箱地址", "建议限制访问角色或按需脱敏。"),
        ("salary", "medium", new Regex(@"工资|薪资|薪酬|salary|payroll|收入|income", RegexOptions.IgnoreCase),
            "可能包含薪资或收入信息", "建议限制访问角色，并考虑按角色配置行级安全。"),
        ("address", "medium", new Regex(@"住址|家庭地址|居住地址|收货地址|address", RegexOptions.IgnoreCase),
            "可能包含详细地址", "建议限制访问角色或只展示到区县级别。"),
        ("personName", "medium", new Regex(@"姓名|客户名|联系人|patient_?name|customer_?name|full_?name|real_?name", RegexOptions.IgnoreCase),
            "可能包含个人姓名", "建议限制访问角色或脱敏展示。"),
        ("ip", "low", new Regex(@"\bip\b|ip地址|ip_addr|ipaddr", RegexOptions.IgnoreCase),
            "可能包含 IP 地址", "建议确认是否需要展示完整地址。")
    };

    private static readonly Regex ScopeFieldPattern = new(
        @"部门|区域|大区|公司|组织|机构|站点|门店|分公司|事业部|region|area|org|dept|department|branch|station|site|company",
        RegexOptions.IgnoreCase);

    private readonly ReportStore _store;
    private readonly XlsxService _xlsx;

    public SensitiveFieldScanner(ReportStore store, XlsxService xlsx)
    {
        _store = store;
        _xlsx = xlsx;
    }

    public SensitiveFieldScanResult Scan(string? sourceId = null, string? project = null, bool includeSamples = false)
    {
        var result = new SensitiveFieldScanResult();
        var normalized = string.IsNullOrWhiteSpace(project) ? null : ProjectDefaults.Normalize(project);
        var sources = _store.DataSources
            .Where(source => string.IsNullOrWhiteSpace(sourceId) ||
                             string.Equals(source.Id, sourceId, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(source.Name, sourceId, StringComparison.OrdinalIgnoreCase))
            .Where(source => normalized is null ||
                             string.Equals(ProjectDefaults.Normalize(source.Project), normalized, StringComparison.OrdinalIgnoreCase))
            .Take(30)
            .ToList();
        if (string.IsNullOrWhiteSpace(sourceId) && normalized is null)
        {
            // Scan all sources only when explicitly requested via a project or source filter;
            // callers that pass nothing get every datasource up to the cap.
        }
        foreach (var source in sources)
        {
            result.SourcesScanned++;
            TableData? data = null;
            if (includeSamples)
            {
                try { data = _xlsx.Read(source); }
                catch { data = null; }
            }
            var scopeFields = source.Columns
                .Select(column => column.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name) && ScopeFieldPattern.IsMatch(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var column in source.Columns)
            {
                var field = (column.Name ?? "").Trim();
                if (field.Length == 0) continue;
                var rule = Rules.FirstOrDefault(item => item.Pattern.IsMatch(field));
                if (rule.Category is null) continue;
                var finding = new SensitiveFieldFinding
                {
                    SourceId = source.Id,
                    SourceName = source.Name,
                    Project = source.Project,
                    Field = field,
                    Type = column.Type ?? "",
                    Category = rule.Category,
                    Severity = rule.Severity,
                    Reason = rule.Reason,
                    Suggestion = rule.Suggestion
                };
                if (scopeFields.Count > 0)
                    finding.Suggestion += " " + Loc.T("可按范围字段（{0}）配置行级安全规则。", string.Join("、", scopeFields.Take(3)));
                if (scopeFields.Count > 0)
                    finding.Suggestion += " " + Loc.T("可参考规则：按角色限制「{0}」列的值；请用 draft_definition 更新数据源前先确认角色名和范围值。", scopeFields[0]);
                if (data is not null && data.IndexOf(field) >= 0)
                {
                    var index = data.IndexOf(field);
                    foreach (var row in data.Rows.Take(50))
                    {
                        var raw = row.Length > index ? Convert.ToString(row[index], CultureInfo.InvariantCulture) : null;
                        if (string.IsNullOrWhiteSpace(raw)) continue;
                        finding.MaskedSamples.Add(Mask(raw));
                        if (finding.MaskedSamples.Count >= 3) break;
                    }
                }
                result.Findings.Add(finding);
            }
        }
        result.Findings = result.Findings
            .OrderByDescending(item => item.Severity == "high")
            .ThenByDescending(item => item.Severity == "medium")
            .ThenBy(item => item.SourceName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Field, StringComparer.CurrentCultureIgnoreCase)
            .Take(200)
            .ToList();
        if (result.SourcesScanned == 0)
            result.Notes.Add(Loc.T("未找到匹配的数据源。"));
        else if (result.Findings.Count == 0)
            result.Notes.Add(Loc.T("未按常见敏感字段命名模式发现候选字段；仍建议结合业务含义人工复核。"));
        else
            result.Notes.Add(Loc.T("以上为基于字段名的启发式建议，不会修改任何定义；应用前请确认角色名、字段含义与合规要求。"));
        return result;
    }

    private static string Mask(string value)
    {
        var text = value.Trim();
        if (text.Length <= 2) return "**";
        if (text.Length <= 6) return text[0] + "***" + text[^1];
        return text[..2] + "****" + text[^2..];
    }
}
