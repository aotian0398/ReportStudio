using System.Collections.Concurrent;
using System.Text.Json;
using ReportStudio.Data;
using ReportStudio.Localization;
using ReportStudio.Models;
using ReportStudio.Schedules;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio.Agent;

public sealed class AgentInspectionFinding
{
    /// <summary>critical | warning | info</summary>
    public string Severity { get; set; } = "info";
    /// <summary>template | alert | schedule | metricSnapshot</summary>
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string? Project { get; set; }
    public string? TargetType { get; set; }
    public string? TargetId { get; set; }
    public string? Link { get; set; }
    public List<string> Items { get; set; } = new();
}

public sealed class AgentInspectionReport
{
    public string Id { get; set; } = "";
    public DateTime GeneratedAt { get; set; } = DateTime.Now;
    public long ElapsedMs { get; set; }
    public int CriticalCount { get; set; }
    public int WarningCount { get; set; }
    public int InfoCount { get; set; }
    public int TemplateCount { get; set; }
    public int AlertCount { get; set; }
    public int ScheduleCount { get; set; }
    public List<AgentInspectionFinding> Findings { get; set; } = new();
}

/// <summary>Small tenant-scoped JSON history of background inspection reports (newest first).</summary>
public sealed class AgentInspectionStore
{
    private static readonly ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _path;
    private readonly object _gate;

    public AgentInspectionStore(AppPaths paths)
    {
        _path = Path.Combine(paths.DataDir, "agent-inspections.json");
        _gate = Gates.GetOrAdd(Path.GetFullPath(_path), _ => new object());
    }

    public string FilePath => _path;

    public IReadOnlyList<AgentInspectionReport> List(int limit = 10)
    {
        lock (_gate)
        {
            return Load().Take(Math.Clamp(limit, 1, 50)).ToList();
        }
    }

    public AgentInspectionReport? Latest()
    {
        lock (_gate)
        {
            return Load().FirstOrDefault();
        }
    }

    public AgentInspectionReport Save(AgentInspectionReport report, int keep = 20)
    {
        lock (_gate)
        {
            var items = Load();
            items.Insert(0, report);
            var trimmed = items
                .GroupBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderByDescending(item => item.GeneratedAt)
                .Take(Math.Clamp(keep, 1, 50))
                .ToList();
            var json = JsonSerializer.Serialize(trimmed, Json.Options);
            var temp = _path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temp, json, new System.Text.UTF8Encoding(false));
            File.Move(temp, _path, true);
            return report;
        }
    }

    private List<AgentInspectionReport> Load()
    {
        try
        {
            if (!File.Exists(_path)) return new List<AgentInspectionReport>();
            var text = File.ReadAllText(_path);
            return JsonSerializer.Deserialize<List<AgentInspectionReport>>(text, Json.Options) ?? new List<AgentInspectionReport>();
        }
        catch
        {
            // A corrupted history must never stop inspections from running.
            return new List<AgentInspectionReport>();
        }
    }
}

/// <summary>
/// Deterministic background inspection of one tenant: template reference health, alert status,
/// overdue/failed schedules and the latest metric snapshot errors. It does not call a model and
/// writes only the report history; it never changes workspace definitions or files.
/// </summary>
public sealed class AgentInspectionService
{
    private readonly ReportStore _store;
    private readonly IBlobStore _blobs;
    private readonly XlsxService _xlsx;
    private readonly MetricSnapshotStore? _metricSnapshots;
    private readonly AppPaths _paths;
    private readonly RowSecurityContext? _security;
    private readonly int _maxTemplates;

    public AgentInspectionService(ReportStore store, IBlobStore blobs, XlsxService xlsx, AppPaths paths,
        MetricSnapshotStore? metricSnapshots = null, RowSecurityContext? security = null, int maxTemplates = 40)
    {
        _store = store;
        _blobs = blobs;
        _xlsx = xlsx;
        _paths = paths;
        _metricSnapshots = metricSnapshots;
        _security = security;
        _maxTemplates = Math.Clamp(maxTemplates, 1, 200);
    }

    public AgentInspectionReport RunInspection(DateTime now, bool save = true)
    {
        var started = DateTime.UtcNow;
        var report = new AgentInspectionReport
        {
            Id = "insp_" + Guid.NewGuid().ToString("N")[..10],
            GeneratedAt = now
        };
        var doctor = new TemplateDoctor(_store, _xlsx, _blobs);
        var templates = _store.Templates.Take(_maxTemplates).ToList();
        report.TemplateCount = templates.Count;
        foreach (var template in templates)
        {
            try
            {
                var health = doctor.Inspect(template);
                if (health.ErrorCount == 0 && health.WarningCount == 0) continue;
                var errors = health.Issues.Where(issue => issue.Severity == "error").ToList();
                var warnings = health.Issues.Where(issue => issue.Severity == "warning").ToList();
                report.Findings.Add(new AgentInspectionFinding
                {
                    Severity = errors.Count > 0 ? "critical" : "warning",
                    Category = "template",
                    Title = errors.Count > 0
                        ? Loc.T("模板「{0}」有 {1} 个无效引用", template.Name, errors.Count)
                        : Loc.T("模板「{0}」有 {1} 个提醒", template.Name, warnings.Count),
                    Detail = string.Join("；", health.Issues.Take(3).Select(issue => issue.Message)),
                    Project = template.Project,
                    TargetType = "template",
                    TargetId = template.Id,
                    Link = "/templates",
                    Items = health.Issues.Take(8).Select(issue =>
                        Loc.T("{0}：{1}", issue.Location ?? Loc.T("模板"), issue.Message)).ToList()
                });
            }
            catch (Exception ex)
            {
                report.Findings.Add(new AgentInspectionFinding
                {
                    Severity = "warning",
                    Category = "template",
                    Title = Loc.T("模板「{0}」检查失败", template.Name),
                    Detail = ex.Message,
                    Project = template.Project,
                    TargetType = "template",
                    TargetId = template.Id,
                    Link = "/templates"
                });
            }
        }

        var triage = new AlertTriageService(_store).Build(now, null, false,
            alert => _security?.CanSeeScope(alert.RowSecurityRole) ?? true);
        report.AlertCount = triage.Total;
        foreach (var item in triage.Items.Take(40))
        {
            report.Findings.Add(new AgentInspectionFinding
            {
                Severity = item.Status is "firing" or "failed" ? "critical" : "warning",
                Category = "alert",
                Title = item.Status switch
                {
                    "firing" => Loc.T("告警「{0}」正在触发", item.Name),
                    "failed" => Loc.T("告警「{0}」执行失败", item.Name),
                    "never" => Loc.T("告警「{0}」尚未运行", item.Name),
                    _ => Loc.T("告警「{0}」超过预期执行时间", item.Name)
                },
                Detail = item.LastMessage ?? item.SuggestedAction,
                Project = item.Project,
                TargetType = "alert",
                TargetId = item.Id,
                Link = "/alerts",
                Items = new List<string> { item.SuggestedAction }
            });
        }

        var scheduleCount = 0;
        foreach (var schedule in _store.Schedules)
        {
            scheduleCount++;
            var due = schedule.Enabled && ScheduleClock.IsDue(schedule, now);
            if (!string.Equals(schedule.LastStatus, "failed", StringComparison.OrdinalIgnoreCase) && !due) continue;
            report.Findings.Add(new AgentInspectionFinding
            {
                Severity = string.Equals(schedule.LastStatus, "failed", StringComparison.OrdinalIgnoreCase) ? "critical" : "warning",
                Category = "schedule",
                Title = string.Equals(schedule.LastStatus, "failed", StringComparison.OrdinalIgnoreCase)
                    ? Loc.T("定时任务「{0}」上次执行失败", schedule.Name)
                    : Loc.T("定时任务「{0}」超过预期执行时间", schedule.Name),
                Detail = schedule.LastMessage ?? Loc.T("检查调度服务是否运行以及任务是否启用。"),
                Project = schedule.Project,
                TargetType = "schedule",
                TargetId = schedule.Id,
                Link = "/schedules"
            });
        }
        foreach (var schedule in _store.MetricSnapshotSchedules)
        {
            scheduleCount++;
            var timing = new ScheduleClock.ScheduleTiming(schedule.Frequency, schedule.DayOfWeek,
                schedule.DayOfMonth, schedule.Time);
            var due = ScheduleClock.IsDue(timing, schedule.Enabled, schedule.LastRunAt, schedule.UpdatedAt, now);
            if (!string.Equals(schedule.LastStatus, "failed", StringComparison.OrdinalIgnoreCase) && !due) continue;
            report.Findings.Add(new AgentInspectionFinding
            {
                Severity = string.Equals(schedule.LastStatus, "failed", StringComparison.OrdinalIgnoreCase) ? "critical" : "warning",
                Category = "schedule",
                Title = string.Equals(schedule.LastStatus, "failed", StringComparison.OrdinalIgnoreCase)
                    ? Loc.T("指标快照定时任务「{0}」上次执行失败", schedule.Name)
                    : Loc.T("指标快照定时任务「{0}」超过预期执行时间", schedule.Name),
                Detail = schedule.LastMessage ?? Loc.T("检查调度服务是否运行以及任务是否启用。"),
                Project = schedule.Project,
                TargetType = "metricSnapshotSchedule",
                TargetId = schedule.Id,
                Link = "/metric-snapshots"
            });
        }
        report.ScheduleCount = scheduleCount;

        if (_metricSnapshots is not null)
        {
            var entries = _metricSnapshots.List(null, null, null, null)
                .Where(entry => _security?.CanSeeScope(entry.RowSecurityRole) ?? true)
                .GroupBy(entry => ProjectDefaults.Normalize(entry.Project), StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(entry => entry.AsOf).ThenByDescending(entry => entry.CreatedAt).First())
                .ToList();
            foreach (var entry in entries.Where(entry => entry.ErrorCount > 0))
            {
                report.Findings.Add(new AgentInspectionFinding
                {
                    Severity = "warning",
                    Category = "metricSnapshot",
                    Title = Loc.T("项目「{0}」最新指标快照有 {1} 个度量值计算失败", entry.Project, entry.ErrorCount),
                    Detail = Loc.T("快照「{0}」（{1}）共 {2} 个度量值。", entry.Name,
                        entry.AsOf.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), entry.MetricCount),
                    Project = entry.Project,
                    TargetType = "metricSnapshot",
                    TargetId = entry.Id,
                    Link = "/metric-snapshots"
                });
            }
        }

        report.Findings = report.Findings
            .OrderBy(finding => finding.Severity switch { "critical" => 0, "warning" => 1, _ => 2 })
            .ThenBy(finding => finding.Category, StringComparer.Ordinal)
            .ThenBy(finding => finding.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(120)
            .ToList();
        report.CriticalCount = report.Findings.Count(finding => finding.Severity == "critical");
        report.WarningCount = report.Findings.Count(finding => finding.Severity == "warning");
        report.InfoCount = report.Findings.Count(finding => finding.Severity == "info");
        report.ElapsedMs = (long)(DateTime.UtcNow - started).TotalMilliseconds;
        if (save) new AgentInspectionStore(_paths).Save(report);
        return report;
    }

}
