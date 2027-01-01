using ReportStudio.Agent;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Tenancy;

namespace ReportStudio.Scheduling;

/// <summary>
/// Periodic deterministic workspace inspection per tenant: template reference health, firing or
/// failed alerts, overdue/failed schedules and metric snapshot errors. One sweep per tenant is
/// guarded by the shared sweep lock so multiple instances do not duplicate work. The worker never
/// calls a model and never edits definitions.
/// </summary>
public sealed class AgentInspectionWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly TenantRegistry _registry;
    private readonly IConfiguration _config;
    private readonly ISweepLock _locks;
    private readonly ILogger<AgentInspectionWorker> _logger;
    private readonly LeaderElection? _leader;

    public AgentInspectionWorker(IServiceScopeFactory scopes, TenantRegistry registry, IConfiguration config,
        ISweepLock locks, ILogger<AgentInspectionWorker> logger, LeaderElection? leader = null)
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
        if (!_config.GetValue("Agent:Inspection:WorkerEnabled", true))
        {
            _logger.LogInformation("Agent inspection worker disabled by configuration");
            return;
        }

        var minutes = Math.Clamp(_config.GetValue("Agent:Inspection:IntervalMinutes", 60), 5, 1440);
        var interval = TimeSpan.FromMinutes(minutes);
        while (!stoppingToken.IsCancellationRequested)
        {
            if (_leader?.IsLeader == false)
                _logger.LogDebug("Agent inspection sweep skipped: this instance is not the singleton leader");
            else
            {
                try { await RunOnceAsync(DateTime.Now, stoppingToken); }
                catch (Exception ex) { _logger.LogError(ex, "Agent inspection sweep failed"); }
            }

            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>One sweep over every tenant; returns the number of tenants inspected.</summary>
    public Task<int> RunOnceAsync(DateTime now, CancellationToken ct = default)
    {
        var count = 0;
        foreach (var tenant in _registry.Tenants.Where(tenant => !tenant.Disabled))
        {
            ct.ThrowIfCancellationRequested();
            using var sweepLock = _locks.TryAcquire("agent-inspection:" + tenant.Id);
            if (sweepLock is null) continue;
            try
            {
                using var scope = _scopes.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<TenantContext>();
                context.Bind(tenant);
                var inspection = scope.ServiceProvider.GetRequiredService<AgentInspectionService>();
                var report = inspection.RunInspection(now);
                count++;
                _logger.LogInformation(
                    "Agent inspection for tenant {TenantId}: {Critical} critical, {Warning} warnings in {Elapsed} ms",
                    tenant.Id, report.CriticalCount, report.WarningCount, report.ElapsedMs);
            }
            catch (Exception ex)
            {
                // One tenant must never stop the sweep for the others.
                _logger.LogWarning(ex, "Agent inspection failed for tenant {TenantId}", tenant.Id);
            }
        }
        return Task.FromResult(count);
    }
}
