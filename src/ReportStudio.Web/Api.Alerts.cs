using ReportStudio.Alerts;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Notifications;
using ReportStudio.Schedules;
using ReportStudio.Scheduling;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;

namespace ReportStudio;

public sealed class AlertToggleRequest
{
    public bool Enabled { get; set; }
}

/// <summary>CRUD plus "run now" for metric threshold alerts.</summary>
public static class AlertApi
{
    public static void MapAlertApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/alerts", (TenantContext context, RowSecurityContext security, TenantAuthorization auth) =>
            Results.Ok(auth.Filter(context.Store.Alerts)
                .Where(alert => security.CanSeeScope(alert.RowSecurityRole))
                .OrderBy(alert => alert.Name, StringComparer.CurrentCulture)
                .Select(alert => View(alert, context.Store, DateTime.Now))));

        api.MapPost("/alerts", (AlertDefinition input, TenantContext context, RowSecurityContext security,
            TenantAuthorization auth) =>
        {
            var error = Validate(input, context.Store, context.Tenant?.NotificationSubscriptions);
            if (error is not null) return Results.BadRequest(new { error });

            input.Id = string.IsNullOrWhiteSpace(input.Id)
                ? "alt_" + Guid.NewGuid().ToString("N")[..10]
                : input.Id.Trim();

            var existing = context.Store.Alerts.FirstOrDefault(item =>
                string.Equals(item.Id, input.Id, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && !security.CanSeeScope(existing.RowSecurityRole))
                return Results.NotFound(new { error = "告警不存在" });
            input.Project = ProjectDefaults.Normalize(input.Project);
            if (auth.GuardWrite(existing, input.Project, input.Folder) is { } denied) return denied;
            var metric = context.Store.FindDefinition(DefinitionKind.Metric, input.MetricId);
            if (auth.GuardDefinition(metric, "无权引用该项目或文件夹中的度量值。") is { } metricDenied)
                return metricDenied;
            // Evaluations run with the creator's row-security scope; edits keep the original scope.
            input.RowSecurityRole = existing is not null
                ? existing.RowSecurityRole
                : security.IsRestricted ? security.Role : null;

            // A new alert should not inherit a stale firing state.
            if (string.IsNullOrWhiteSpace(input.LastStatus)) input.LastRunAt = null;

            try { return Results.Ok(View(context.Store.Save(input), context.Store, DateTime.Now)); }
            catch (Exception ex) { return Results.BadRequest(new { error = ApiError.Safe(ex) }); }
        });

        api.MapDelete("/alerts/{id}", (string id, TenantContext context, RowSecurityContext security,
            TenantAuthorization auth) =>
        {
            var alert = context.Store.Alerts.FirstOrDefault(item => item.Id == id);
            if (alert is null || !security.CanSeeScope(alert.RowSecurityRole))
                return Results.NotFound(new { error = "告警不存在" });
            if (auth.GuardDefinition(alert) is { } denied) return denied;
            return context.Store.DeleteAlert(id)
                ? Results.NoContent()
                : Results.NotFound(new { error = "告警不存在" });
        });

        api.MapPost("/alerts/{id}/toggle", (string id, AlertToggleRequest request, TenantContext context,
            RowSecurityContext security, TenantAuthorization auth) =>
        {
            var alert = context.Store.Alerts.FirstOrDefault(item => item.Id == id);
            if (alert is null || !security.CanSeeScope(alert.RowSecurityRole))
                return Results.NotFound(new { error = "告警不存在" });
            if (auth.GuardDefinition(alert) is { } denied) return denied;
            alert.Enabled = request.Enabled;
            return Results.Ok(View(context.Store.Save(alert), context.Store, DateTime.Now));
        });

        // Evaluate immediately; with notify=false this doubles as the designer's "test" button.
        api.MapPost("/alerts/{id}/run", async (string id, bool? notify, TenantContext context,
            XlsxService xlsx, MetricEngine metrics, NotificationService notifier, RowSecurityContext security,
            TenantAuthorization auth) =>
        {
            var alert = context.Store.Alerts.FirstOrDefault(item => item.Id == id);
            if (alert is null || !security.CanSeeScope(alert.RowSecurityRole))
                return Results.NotFound(new { error = "告警不存在" });
            if (auth.GuardDefinition(alert) is { } denied) return denied;

            // Evaluate as the alert's own scope so an administrator's manual run produces the same
            // numbers as the scheduled evaluation (and never sees more rows than the owner of the alert).
            var callerRole = security.Role;
            security.Role = alert.RowSecurityRole;
            try
            {
                var previous = alert.LastStatus;
                var outcome = AlertEvaluator.Evaluate(alert, context.Store, xlsx, metrics, DateTime.Now, context.Snapshots);
                var failed = outcome.Value is null && outcome.MetricName.Length == 0;

                alert.LastRunAt = DateTime.Now;
                alert.LastValue = outcome.Value;
                alert.LastMessage = outcome.Message;
                alert.LastStatus = failed ? "failed" : outcome.Firing ? "firing" : "ok";

                var sent = false;
                var deliveries = new List<NotificationDeliveryResult>();
                if (notify == true && !failed && AlertEvaluator.ShouldNotify(alert, outcome, previous))
                {
                    deliveries = (await notifier.SendAlertAsync(AlertEvaluator.Subject(alert, outcome), outcome.Message,
                        context.Tenant?.NotificationSubscriptions, alert.SubscriptionIds, alert.Emails,
                        alert.WeComWebhooks)).ToList();
                    var failure = deliveries.FirstOrDefault(item => !item.Ok && !item.Skipped);
                    if (failure is not null)
                        alert.LastMessage = outcome.Message + $"（通知发送失败：{failure.Error}）";
                    else
                        alert.LastNotifiedAt = DateTime.Now;
                    sent = deliveries.Any(item => item.Ok);
                }

                context.Store.Save(alert);
                return Results.Ok(new
                {
                    firing = outcome.Firing,
                    value = outcome.Value,
                    message = alert.LastMessage,
                    notified = sent,
                    status = alert.LastStatus,
                    deliveries = deliveries.Select(item => new
                    {
                        item.Channel,
                        item.SubscriptionId,
                        item.SubscriptionName,
                        item.Ok,
                        item.Skipped,
                        item.Error
                    })
                });
            }
            finally
            {
                security.Role = callerRole;
            }
        });

        api.MapGet("/alerts/status", (IConfiguration config) =>
        {
            var options = NotifyOptionsFactory.FromConfiguration(config);
            return Results.Ok(new
            {
                smtpConfigured = options.SmtpConfigured,
                smtpFrom = config["Notify:Smtp:From"],
                workerEnabled = config.GetValue("Alerts:WorkerEnabled", true),
                channels = NotificationChannels.All
            });
        });
    }

    private static string? Validate(AlertDefinition input, ReportStore store,
        IReadOnlyList<NotificationSubscription>? subscriptions)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return "请填写告警名称";
        if (input.Name.Length > 60) return "告警名称最多 60 个字符";

        var metricId = (input.MetricId ?? "").Trim();
        if (metricId.Length == 0) return "请选择要监控的度量值";
        var metric = store.Metrics.FirstOrDefault(item =>
            string.Equals(item.Id, metricId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, metricId, StringComparison.OrdinalIgnoreCase));
        if (metric is null) return $"度量值不存在：{metricId}";
        if (!string.IsNullOrWhiteSpace(metric.GroupBy)) return "序列度量（带分组字段）不能用于告警，请选择一个标量指标";
        input.MetricId = metric.Id;

        input.Operator = AlertEvaluator.NormalizeOperator(input.Operator);
        if (!double.IsFinite(input.Threshold)) input.Threshold = 0;

        input.Frequency = (input.Frequency ?? "").Trim().ToLowerInvariant();
        if (input.Frequency is not ("daily" or "weekly" or "monthly")) return "频率只支持 daily / weekly / monthly";
        if (!ScheduleClock.TryParseTime(input.Time, out _)) return "执行时间格式应为 HH:mm";
        input.Time = (input.Time ?? "").Trim();
        input.DayOfWeek = Math.Clamp(input.DayOfWeek, 1, 7);
        input.DayOfMonth = Math.Clamp(input.DayOfMonth, 1, 31);

        input.PeriodMode = (input.PeriodMode ?? "").Trim().ToLowerInvariant();
        if (!ScheduledJobFactory.PeriodModes.Contains(input.PeriodMode)) input.PeriodMode = "none";

        input.CompareMode = (input.CompareMode ?? "").Trim().ToLowerInvariant();
        if (input.CompareMode is not ("prev" or "yoy")) input.CompareMode = "none";

        input.Emails = (input.Emails ?? new List<string>())
            .Select(email => (email ?? "").Trim())
            .Where(email => email.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();
        if (input.Emails.Any(email => email.Length > 200 || !email.Contains('@')))
            return "收件人邮箱格式不正确";

        input.WeComWebhooks = (input.WeComWebhooks ?? new List<string>())
            .Select(url => (url ?? "").Trim())
            .Where(url => url.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToList();
        if (input.WeComWebhooks.Any(url => url.Length > 500 ||
                                           !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                                           !url.Contains("qyapi.weixin.qq.com", StringComparison.OrdinalIgnoreCase)))
            return "企业微信 Webhook 必须是 qyapi.weixin.qq.com 的 https 地址";

        input.SubscriptionIds = NotificationApi.NormalizeSubscriptionIds(input.SubscriptionIds, subscriptions,
            out var subscriptionError);
        if (subscriptionError is not null) return subscriptionError;

        input.Params = (input.Params ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
            .Take(50)
            .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value ?? "", StringComparer.OrdinalIgnoreCase);

        return null;
    }

    private static object View(AlertDefinition alert, ReportStore store, DateTime now) => new
    {
        alert.Id,
        alert.Name,
        alert.Project,
        alert.MetricId,
        alert.RowSecurityRole,
        metricName = store.Metrics.FirstOrDefault(metric =>
            string.Equals(metric.Id, alert.MetricId, StringComparison.OrdinalIgnoreCase))?.Name,
        alert.Operator,
        alert.Threshold,
        alert.Frequency,
        alert.DayOfWeek,
        alert.DayOfMonth,
        alert.Time,
        alert.PeriodMode,
        alert.CompareMode,
        alert.Params,
        alert.Emails,
        alert.WeComWebhooks,
        alert.SubscriptionIds,
        alert.NotifyOnChangeOnly,
        alert.Enabled,
        alert.LastRunAt,
        alert.LastStatus,
        alert.LastValue,
        alert.LastMessage,
        alert.LastNotifiedAt,
        nextRunAt = ScheduleClock.NextRun(ScheduleClock.ScheduleTiming.From(alert), alert.LastRunAt ?? alert.UpdatedAt),
        alert.Version,
        alert.UpdatedAt
    };
}
