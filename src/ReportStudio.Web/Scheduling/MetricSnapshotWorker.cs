using ReportStudio.Metrics;
using ReportStudio.Schedules;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio.Scheduling;

/// <summary>
/// Fires due metric snapshot schedules. Mirrors <see cref="AlertWorker"/>: a 30 s sweep over
/// every tenant, LastRunAt persisted so a restart does not re-run the same occurrence, and each
/// capture evaluated under the schedule creator's row-security scope.
/// </summary>
public sealed class MetricSnapshotWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TenantRegistry _registry;
    private readonly IConfiguration _config;
    private readonly ILogger<MetricSnapshotWorker> _logger;
    private readonly LeaderElection? _leader;

    public MetricSnapshotWorker(IServiceScopeFactory scopes, TenantRegistry registry, IConfiguration config,
        ILogger<MetricSnapshotWorker> logger, LeaderElection? leader = null)
    {
        _scopes = scopes;
        _registry = registry;
        _config = config;
        _logger = logger;
        _leader = leader;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.GetValue("MetricSnapshots:WorkerEnabled", true))
        {
            _logger.LogInformation("Metric snapshot worker disabled by configuration");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Clamp(_config.GetValue("MetricSnapshots:PollSeconds", 30), 5, 600));
        while (!stoppingToken.IsCancellationRequested)
        {
            if (_leader?.IsLeader == false)
                _logger.LogDebug("Metric snapshot sweep skipped: this instance is not the singleton leader");
            else
            {
                try { await RunOnceAsync(DateTime.Now, stoppingToken); }
                catch (Exception ex) { _logger.LogError(ex, "Metric snapshot sweep failed"); }
            }

            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>One sweep over every tenant (visible for tests and manual triggers).</summary>
    public async Task<int> RunOnceAsync(DateTime now, CancellationToken ct = default)
    {
        var captured = 0;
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
                _logger.LogWarning(ex, "Cannot bind tenant {TenantId} for metric snapshots", tenant.Id);
                continue;
            }

            var store = context.Store;
            var service = scope.ServiceProvider.GetRequiredService<MetricSnapshotService>();
            var security = scope.ServiceProvider.GetRequiredService<RowSecurityContext>();

            foreach (var schedule in store.MetricSnapshotSchedules.Where(item => item.Enabled).ToList())
            {
                var timing = new ScheduleClock.ScheduleTiming(schedule.Frequency, schedule.DayOfWeek,
                    schedule.DayOfMonth, schedule.Time);
                if (!ScheduleClock.IsDue(timing, schedule.Enabled, schedule.LastRunAt, schedule.UpdatedAt, now))
                    continue;

                security.Role = schedule.RowSecurityRole;
                try
                {
                    MetricSnapshotScheduleRunner.Run(schedule, service, now);
                    captured++;
                }
                catch (Exception ex)
                {
                    schedule.LastRunAt = now;
                    schedule.LastStatus = "failed";
                    schedule.LastMessage = ex.Message;
                    _logger.LogWarning(ex, "Metric snapshot schedule {ScheduleId} failed", schedule.Id);
                }
                finally
                {
                    security.Role = null;
                }

                try { store.Save(schedule); }
                catch (Exception ex) { _logger.LogWarning(ex, "Saving metric snapshot schedule {ScheduleId} failed", schedule.Id); }
            }
        }
        return captured;
    }
}
