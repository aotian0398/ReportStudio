using ReportStudio.Alerts;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Notifications;
using ReportStudio.Schedules;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio.Scheduling;

/// <summary>
/// Fires due metric alerts. Mirrors <see cref="ScheduleWorker"/>: a 30 s sweep, LastRunAt persisted
/// so a restart does not re-run the same occurrence, and notifications only when the state changes.
/// </summary>
public sealed class AlertWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TenantRegistry _registry;
    private readonly IConfiguration _config;
    private readonly ILogger<AlertWorker> _logger;
    private readonly LeaderElection? _leader;

    public AlertWorker(IServiceScopeFactory scopes, TenantRegistry registry, IConfiguration config,
        ILogger<AlertWorker> logger, LeaderElection? leader = null)
    {
        _scopes = scopes;
        _registry = registry;
        _config = config;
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
                continue;
            }

            var store = context.Store;
            var xlsx = scope.ServiceProvider.GetRequiredService<XlsxService>();
            var metrics = scope.ServiceProvider.GetRequiredService<MetricEngine>();
            var notifier = scope.ServiceProvider.GetService<NotificationService>();
            var security = scope.ServiceProvider.GetRequiredService<RowSecurityContext>();

            foreach (var alert in store.Alerts.Where(item => item.Enabled).ToList())
            {
                if (!ScheduleClock.IsDue(ScheduleClock.ScheduleTiming.From(alert), alert.Enabled,
                        alert.LastRunAt, alert.UpdatedAt, now))
                    continue;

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

                if (notify && notifier is not null && !failed &&
                    AlertEvaluator.ShouldNotify(alert, outcome, previousStatus))
                {
                    await notifier.SendAlertAsync(AlertEvaluator.Subject(alert, outcome), outcome.Message,
                        alert.Emails, alert.WeComWebhooks);
                    alert.LastNotifiedAt = now;
                }

                try { store.Save(alert); }
                catch (Exception ex) { _logger.LogWarning(ex, "Saving alert {AlertId} failed", alert.Id); }

                if (outcome.Firing) fired++;
            }
        }

        return fired;
    }
}
