using ReportStudio.Schedules;
using ReportStudio.Storage.Persistence;
using ReportStudio.Tenancy;

namespace ReportStudio.Scheduling;

/// <summary>
/// Fires due schedules. A simple poll (30 s) is enough for minute-level schedules; the schedule's
/// LastRunAt is persisted so a restart does not re-run the same occurrence. With several instances
/// the per-tenant sweep lock makes sure only one of them enqueues an occurrence.
/// </summary>
public sealed class ScheduleWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TenantRegistry _registry;
    private readonly IJobQueue _queue;
    private readonly IConfiguration _config;
    private readonly ISweepLock _locks;
    private readonly ILogger<ScheduleWorker> _logger;
    private readonly LeaderElection? _leader;

    public ScheduleWorker(IServiceScopeFactory scopes, TenantRegistry registry, IJobQueue queue,
        IConfiguration config, ISweepLock locks, ILogger<ScheduleWorker> logger, LeaderElection? leader = null)
    {
        _scopes = scopes;
        _registry = registry;
        _queue = queue;
        _config = config;
        _locks = locks;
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
            // Another instance is already sweeping this tenant: it will enqueue the due occurrences.
            using var sweepLock = _locks.TryAcquire("schedules:" + tenant.Id);
            if (sweepLock is null)
            {
                _logger.LogDebug("Skipping schedule sweep for tenant {TenantId}: another instance holds the lock",
                    tenant.Id);
                continue;
            }

            try
            {
                SweepTenant(tenant, now);
            }
            catch (Exception ex)
            {
                // One tenant must never stop the sweep for the others.
                _logger.LogWarning(ex, "Schedule sweep failed for tenant {TenantId}", tenant.Id);
            }
        }
    }

    private void SweepTenant(Tenant tenant, DateTime now)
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
            return;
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
