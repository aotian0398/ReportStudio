using ReportStudio.Data;
using ReportStudio.Tenancy;

namespace ReportStudio;

/// <summary>
/// Optional scheduled extract warm-up/refresh. Disabled by default; enable with
/// <c>Extracts:PrewarmIntervalMinutes</c> (&gt; 0). Refreshes default-parameter extracts for
/// supported database sources of every tenant. Manual management stays under /extracts.
/// </summary>
public sealed class ExtractPrewarmService : BackgroundService
{
    private readonly TenantRegistry _registry;
    private readonly IConfiguration _config;
    private readonly ExtractStoreOptions _options;
    private readonly ILogger<ExtractPrewarmService> _logger;
    private readonly LeaderElection? _leader;

    public ExtractPrewarmService(TenantRegistry registry, IConfiguration config,
        ExtractStoreOptions options, ILogger<ExtractPrewarmService> logger, LeaderElection? leader = null)
    {
        _registry = registry;
        _config = config;
        _options = options;
        _logger = logger;
        _leader = leader;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalMinutes = _config.GetValue("Extracts:PrewarmIntervalMinutes", 0);
        if (intervalMinutes <= 0) return;
        var initialSeconds = Math.Max(0, _config.GetValue("Extracts:PrewarmInitialDelaySeconds", 30));
        try { await Task.Delay(TimeSpan.FromSeconds(initialSeconds), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            if (_leader?.IsLeader == false)
                _logger.LogDebug("Extract prewarm skipped: this instance is not the singleton leader");
            else
            {
                try { Sweep(); }
                catch (Exception ex) { _logger.LogError(ex, "Extract prewarm sweep failed"); }
            }
            try { await Task.Delay(TimeSpan.FromMinutes(Math.Clamp(intervalMinutes, 1, 24 * 60)), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public void Sweep()
    {
        foreach (var tenant in _registry.Tenants)
        {
            try
            {
                var store = _registry.StoreFor(tenant.Id);
                var files = _registry.DataFilesFor(tenant.Id);
                var paths = _registry.PathsFor(tenant.Id);
                var xlsx = new XlsxService(files, store, null, paths, _options);
                var refreshed = 0;
                var failed = 0;
                foreach (var source in store.DataSources.Where(source =>
                             source.IsDatabase && XlsxService.CanMaterializeDatabaseSource(source)))
                {
                    try
                    {
                        var info = xlsx.RefreshDatabaseExtract(source, null);
                        if (info is not null) refreshed++;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        _logger.LogWarning(ex, "Extract prewarm failed for tenant {TenantId}, source {SourceId}",
                            tenant.Id, source.Id);
                    }
                }
                if (refreshed + failed > 0)
                    _logger.LogInformation("Extract prewarm tenant {TenantId}: {Refreshed} refreshed, {Failed} failed",
                        tenant.Id, refreshed, failed);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Extract prewarm skipped tenant {TenantId}", tenant.Id);
            }
        }
    }
}
