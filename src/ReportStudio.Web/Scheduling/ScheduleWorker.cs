using ReportStudio.Schedules;
using ReportStudio.Storage.Persistence;
using ReportStudio.Tenancy;

namespace ReportStudio.Scheduling;

/// <summary>
/// Fires due schedules. A simple poll (30 s) is enough for minute-level schedules; the schedule's
/// LastRunAt is persisted so a restart does not re-run the same occurrence.
/// </summary>
public sealed class ScheduleWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TenantRegistry _registry;
    private readonly IJobQueue _queue;
    private readonly IConfiguration _config;
    private readonly ILogger<ScheduleWorker> _logger;
    private readonly LeaderElection? _leader;

    public ScheduleWorker(IServiceScopeFactory scopes, TenantRegistry registry, IJobQueue queue,
        IConfiguration config, ILogger<ScheduleWorker> logger, LeaderElection? leader = null)
    {
        _scopes = scopes;
        _registry = registry;
        _queue = queue;
        _config = config;
        _logger = logger;
        _leader = leader;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.GetValue("Schedules:WorkerEnabled", true))
        {
            _logger.LogInformation("Schedule worker disabled by configuration");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Clamp(_config.GetValue("Schedules:PollSeconds", 30), 5, 600));
        while (!stoppingToken.IsCancellationRequested)
        {
            if (_leader?.IsLeader == false)
                _logger.LogDebug("Schedule sweep skipped: this instance is not the singleton leader");
            else
            {
                try { RunOnce(DateTime.Now); }
                catch (Exception ex) { _logger.LogError(ex, "Schedule sweep failed"); }
            }

            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>One sweep over every tenant (visible for tests and manual triggers).</summary>
    public void RunOnce(DateTime now)
    {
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
                _logger.LogWarning(ex, "Cannot bind tenant {TenantId} for schedules", tenant.Id);
                continue;
            }

            var store = context.Store;
            foreach (var schedule in store.Schedules.Where(item => item.Enabled).ToList())
            {
                if (!ScheduleClock.IsDue(schedule, now)) continue;

                try
                {
                    var job = ScheduledJobFactory.Enqueue(context, _queue, schedule, now, _config);
                    schedule.LastRunAt = now;
                    schedule.LastStatus = "queued";
                    schedule.LastJobId = job.Id;
                    schedule.LastMessage = null;
                    store.Save(schedule);
                    _logger.LogInformation("Schedule {Schedule} queued job {Job}", schedule.Name, job.Id);
                }
                catch (Exception ex)
                {
                    schedule.LastRunAt = now;
                    schedule.LastStatus = "failed";
                    schedule.LastMessage = ex.Message;
                    try { store.Save(schedule); } catch { /* keep the sweep going */ }
                    _logger.LogWarning(ex, "Schedule {Schedule} failed to enqueue", schedule.Name);
                }
            }
        }
    }
}
