using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Schedules;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio;

public sealed class MetricSnapshotRequest
{
    public string? Project { get; set; }
    public string? Name { get; set; }
    public DateTime? AsOf { get; set; }
    public string? Note { get; set; }

    /// <summary>Metric ids / names; null or empty = all metrics in the project.</summary>
    public List<string>? MetricIds { get; set; }
    public Dictionary<string, string>? Parameters { get; set; }
}

public sealed class MetricSnapshotToggleRequest
{
    public bool Enabled { get; set; }
}

/// <summary>Manual metric snapshots, deterministic metric history and scheduled captures.</summary>
public static class MetricSnapshotApi
{
    public static void MapMetricSnapshotApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/metric-snapshots", (TenantContext context, string? project, string? metricId,
            DateTime? from, DateTime? to, int? limit, RowSecurityContext security) =>
        {
            var entries = context.MetricSnapshots.List(project, metricId, from, to)
                .Where(entry => security.CanSeeScope(entry.RowSecurityRole))
                .Take(Math.Clamp(limit ?? 200, 1, 500));
            return Results.Ok(entries);
        });

        api.MapGet("/metric-snapshots/history", (string metricId, TenantContext context, MetricHistoryService history,
            string? project, DateTime? from, DateTime? to, int? limit, RowSecurityContext security) =>
        {
            if (string.IsNullOrWhiteSpace(metricId))
                return Results.BadRequest(new { error = "请提供 metricId" });
            var result = history.Build(new[] { metricId.Trim() }, project, from, to,
                entry => security.CanSeeScope(entry.RowSecurityRole), limit ?? 200).First();
            return Results.Ok(result);
        });

        api.MapPost("/metric-snapshots", (MetricSnapshotRequest request, TenantContext context,
            MetricSnapshotService service, RowSecurityContext security) =>
        {
            try
            {
                var snapshot = service.Capture(new MetricSnapshotCaptureRequest
                {
                    Project = request.Project,
                    Name = request.Name,
                    AsOf = request.AsOf,
                    Note = request.Note,
                    MetricIds = request.MetricIds,
                    Parameters = request.Parameters,
                    Source = "manual",
                    RowSecurityRole = security.IsRestricted ? security.Role : null
                });
                return Results.Ok(snapshot);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapGet("/metric-snapshots/{id}", (string id, TenantContext context, RowSecurityContext security) =>
        {
            var snapshot = context.MetricSnapshots.Get(id);
            return snapshot is null || !security.CanSeeScope(snapshot.RowSecurityRole)
                ? Results.NotFound(new { error = "指标快照不存在" })
                : Results.Ok(snapshot);
        });

        api.MapDelete("/metric-snapshots/{id}", (string id, TenantContext context, RowSecurityContext security) =>
        {
            var entry = context.MetricSnapshots.List().FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (entry is null || !security.CanSeeScope(entry.RowSecurityRole))
                return Results.NotFound(new { error = "指标快照不存在" });
            return context.MetricSnapshots.Delete(id)
                ? Results.NoContent()
                : Results.NotFound(new { error = "指标快照不存在" });
        });

        // ------------------------------------------------------------ schedules

        api.MapGet("/metric-snapshot-schedules", (TenantContext context, RowSecurityContext security) =>
            Results.Ok(context.Store.MetricSnapshotSchedules
                .Where(schedule => security.CanSeeScope(schedule.RowSecurityRole))
                .OrderBy(schedule => schedule.Name, StringComparer.CurrentCulture)));

        api.MapPost("/metric-snapshot-schedules", (MetricSnapshotSchedule input, TenantContext context,
            RowSecurityContext security) =>
        {
            var error = ValidateSchedule(input, context.Store);
            if (error is not null) return Results.BadRequest(new { error });

            input.Id = string.IsNullOrWhiteSpace(input.Id)
                ? "mss_" + Guid.NewGuid().ToString("N")[..10]
                : input.Id.Trim();
            var existing = context.Store.MetricSnapshotSchedules.FirstOrDefault(item =>
                string.Equals(item.Id, input.Id, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && !security.CanSeeScope(existing.RowSecurityRole))
                return Results.NotFound(new { error = "定时快照计划不存在" });

            input.RowSecurityRole = existing is not null
                ? existing.RowSecurityRole
                : security.IsRestricted ? security.Role : null;
            input.Project = ProjectDefaults.Normalize(input.Project);
            try { return Results.Ok(context.Store.Save(input)); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapDelete("/metric-snapshot-schedules/{id}", (string id, TenantContext context, RowSecurityContext security) =>
        {
            var schedule = context.Store.MetricSnapshotSchedules.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (schedule is null || !security.CanSeeScope(schedule.RowSecurityRole))
                return Results.NotFound(new { error = "定时快照计划不存在" });
            return context.Store.DeleteMetricSnapshotSchedule(schedule.Id)
                ? Results.NoContent()
                : Results.NotFound(new { error = "定时快照计划不存在" });
        });

        api.MapPost("/metric-snapshot-schedules/{id}/toggle", (string id, MetricSnapshotToggleRequest request,
            TenantContext context, RowSecurityContext security) =>
        {
            var schedule = context.Store.MetricSnapshotSchedules.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (schedule is null || !security.CanSeeScope(schedule.RowSecurityRole))
                return Results.NotFound(new { error = "定时快照计划不存在" });
            schedule.Enabled = request.Enabled;
            return Results.Ok(context.Store.Save(schedule));
        });

        // Capture immediately under the schedule's own row-security scope, exactly like a due run.
        api.MapPost("/metric-snapshot-schedules/{id}/run", (string id, TenantContext context,
            MetricSnapshotService service, RowSecurityContext security) =>
        {
            var schedule = context.Store.MetricSnapshotSchedules.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (schedule is null || !security.CanSeeScope(schedule.RowSecurityRole))
                return Results.NotFound(new { error = "定时快照计划不存在" });

            var callerRole = security.Role;
            security.Role = schedule.RowSecurityRole;
            try
            {
                var now = DateTime.Now;
                MetricSnapshot snapshot;
                try
                {
                    snapshot = MetricSnapshotScheduleRunner.Run(schedule, service, now);
                }
                catch (Exception ex)
                {
                    schedule.LastRunAt = now;
                    schedule.LastStatus = "failed";
                    schedule.LastMessage = ex.Message;
                    context.Store.Save(schedule);
                    return Results.BadRequest(new { error = ex.Message, schedule });
                }
                context.Store.Save(schedule);
                return Results.Ok(new { snapshotId = snapshot.Id, schedule, snapshot });
            }
            finally
            {
                security.Role = callerRole;
            }
        });
    }

    private static string? ValidateSchedule(MetricSnapshotSchedule input, ReportStore store)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return "请填写定时快照名称";
        if (input.Name.Trim().Length > 60) return "定时快照名称不能超过 60 个字符";
        input.Name = input.Name.Trim();
        input.Project = ProjectDefaults.Normalize(input.Project);

        input.Frequency = (input.Frequency ?? "").Trim().ToLowerInvariant();
        if (input.Frequency is not ("daily" or "weekly" or "monthly"))
            return "频率只支持 daily / weekly / monthly";
        if (!ScheduleClock.TryParseTime(input.Time, out _)) return "执行时间格式应为 HH:mm";
        input.Time = (input.Time ?? "").Trim();
        input.DayOfWeek = Math.Clamp(input.DayOfWeek, 1, 7);
        input.DayOfMonth = Math.Clamp(input.DayOfMonth, 1, 31);

        var projectMetrics = store.Metrics
            .Where(metric => string.Equals(ProjectDefaults.Normalize(metric.Project), input.Project,
                StringComparison.OrdinalIgnoreCase))
            .ToList();
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in input.MetricIds ?? new List<string>())
        {
            var key = (raw ?? "").Trim();
            if (key.Length == 0) continue;
            var metric = projectMetrics.FirstOrDefault(item =>
                             string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)) ??
                         projectMetrics.FirstOrDefault(item =>
                             string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
            if (metric is null) return $"项目「{input.Project}」中不存在度量值：{key}";
            if (seen.Add(metric.Id)) ids.Add(metric.Id);
        }
        input.MetricIds = ids;
        if (ids.Count > 300) return "一份快照最多保存 300 个度量值";
        return null;
    }
}
