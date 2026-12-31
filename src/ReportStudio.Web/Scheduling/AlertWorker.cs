using ReportStudio.Alerts;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Notifications;
using ReportStudio.Schedules;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Tenancy;

namespace ReportStudio.Scheduling;

/// <summary>
/// Fires due metric alerts. Mirrors <see cref="ScheduleWorker"/>: a 30 s sweep, LastRunAt persisted
/// so a restart does not re-run the same occurrence, and notifications only when the state changes.
/// With several instances the per-tenant sweep lock makes sure only one of them evaluates and
/// notifies; the run is persisted before the notification is sent, so a failing notifier cannot
/// turn into a notification storm.
/// </summary>
public sealed class AlertWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TenantRegistry _registry;
    private readonly IConfiguration _config;
    private readonly ISweepLock _locks;
    private readonly ILogger<AlertWorker> _logger;
    private readonly LeaderElection? _leader;

    public AlertWorker(IServiceScopeFactory scopes, TenantRegistry registry, IConfiguration config,
        ISweepLock locks, ILogger<AlertWorker> logger, LeaderElection? leader = null)
    {
        _scopes = scopes;
        _registry = registry;
        _config = config;
        _locks = locks;
        _logger = logger;
        _leader = leader;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.GetValue("Alerts:WorkerEnabled", true))
        {
            _logger.LogInformation("Alert worker disabled by configuration");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Clamp(_config.GetValue("Alerts:PollSeconds", 30), 5, 600));
        while (!stoppingToken.IsCancellationRequested)
        {
            if (_leader?.IsLeader == false)
                _logger.LogDebug("Alert sweep skipped: this instance is not the singleton leader");
            else
            {
                try { await RunOnceAsync(DateTime.Now, notify: true, stoppingToken); }
                catch (Exception ex) { _logger.LogError(ex, "Alert sweep failed"); }
            }

            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>One sweep over every tenant. <paramref name="notify"/> false evaluates only (tests).</summary>
    public async Task<int> RunOnceAsync(DateTime now, bool notify, CancellationToken ct = default)
    {
        var fired = 0;
        foreach (var tenant in _registry.Tenants.Where(tenant => !tenant.Disabled))
        {
            // Another instance is already sweeping this tenant: it will evaluate the due alerts.
            using var sweepLock = _locks.TryAcquire("alerts:" + tenant.Id);
            if (sweepLock is null)
            {
                _logger.LogDebug("Skipping alert sweep for tenant {TenantId}: another instance holds the lock",
                    tenant.Id);
                continue;
            }

            try
            {
                fired += await SweepTenantAsync(tenant, now, notify, ct);
            }
            catch (Exception ex)
            {
                // One tenant must never stop the sweep for the others.
                _logger.LogWarning(ex, "Alert sweep failed for tenant {TenantId}", tenant.Id);
            }
        }

        return fired;
    }

    private async Task<int> SweepTenantAsync(Tenant tenant, DateTime now, bool notify, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        TenantContext context;
        try
        {
            context = scope.ServiceProvider.GetRequiredService<TenantContext>();
            context.Bind(tenant);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cannot bind tenant {TenantId} for alerts", tenant.Id);
            return 0;
        }

        var store = context.Store;
        var xlsx = scope.ServiceProvider.GetRequiredService<XlsxService>();
        var metrics = scope.ServiceProvider.GetRequiredService<MetricEngine>();
        var notifier = scope.ServiceProvider.GetService<NotificationService>();
        var security = scope.ServiceProvider.GetRequiredService<RowSecurityContext>();

        var fired = 0;
        foreach (var alert in store.Alerts.Where(item => item.Enabled).ToList())
        {
            if (!ScheduleClock.IsDue(ScheduleClock.ScheduleTiming.From(alert), alert.Enabled,
                    alert.LastRunAt, alert.UpdatedAt, now))
                continue;

            try
            {
                var previousStatus = alert.LastStatus;
                AlertOutcome outcome;
                // A tenant-defined role alert is evaluated with that role's row filter; alerts created
                // by Owner / Member keep running as a system identity (no role), as before.
                security.Role = alert.RowSecurityRole;
                try
                {
                    outcome = AlertEvaluator.Evaluate(alert, store, xlsx, metrics, now, context.Snapshots);
                }
                finally
                {
                    security.Role = null;
                }

                var failed = outcome.Value is null && outcome.MetricName.Length == 0;
                alert.LastRunAt = now;
                alert.LastValue = outcome.Value;
                alert.LastMessage = outcome.Message;
                alert.LastStatus = failed ? "failed" : outcome.Firing ? "firing" : "ok";

                // Persist the run before notifying: a crash — or a notifier that throws — must not
                // make the next sweep evaluate and announce the same occurrence again.
                TrySave(alert, store);

                if (notify && notifier is not null && !failed &&
                    AlertEvaluator.ShouldNotify(alert, outcome, previousStatus))
                {
                    try
                    {
                        var results = await notifier.SendAlertAsync(AlertEvaluator.Subject(alert, outcome), outcome.Message,
                            tenant.NotificationSubscriptions, alert.SubscriptionIds, alert.Emails, alert.WeComWebhooks);
                        var failure = results.FirstOrDefault(item => !item.Ok && !item.Skipped);
                        if (failure is not null)
                        {
                            // Recorded on the alert and in the log; the next occurrence (or a manual run)
                            // retries. No retry storm: the occurrence is already marked as run.
                            _logger.LogWarning("Sending alert {AlertId} via {Channel} failed: {Error}",
                                alert.Id, failure.Channel, failure.Error);
                            alert.LastMessage = outcome.Message + $"（通知发送失败：{failure.Error}）";
                        }
                        else
                        {
                            alert.LastNotifiedAt = now;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Sending alert {AlertId} failed", alert.Id);
                        alert.LastMessage = outcome.Message + $"（通知发送失败：{ex.Message}）";
                    }

                    TrySave(alert, store);
                }

                if (outcome.Firing) fired++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Evaluating alert {AlertId} failed", alert.Id);
            }
        }

        return fired;
    }

    private void TrySave(AlertDefinition alert, ReportStore store)
    {
        try { store.Save(alert); }
        catch (Exception ex) { _logger.LogWarning(ex, "Saving alert {AlertId} failed", alert.Id); }
    }
}
