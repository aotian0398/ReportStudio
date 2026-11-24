using ReportStudio.Tenancy;

namespace ReportStudio;

/// <summary>Deletes expired reports, uploads, temp files and job history once an hour.</summary>
public sealed class CleanupService : BackgroundService
{
    private readonly TenantRegistry _registry;
    private readonly IConfiguration _config;
    private readonly ILogger<CleanupService> _logger;

    public CleanupService(TenantRegistry registry, IConfiguration config, ILogger<CleanupService> logger)
    {
        _registry = registry;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the host finish starting before the first sweep.
        try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try { Sweep(); }
            catch (Exception ex) { _logger.LogError(ex, "Cleanup sweep failed"); }

            try { await Task.Delay(TimeSpan.FromHours(1), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public void Sweep()
    {
        var reportDays = _config.GetValue("Retention:ReportDays", 30);
        var uploadDays = _config.GetValue("Retention:UploadDays", 7);
        var jobDays = _config.GetValue("Retention:JobDays", 30);
        var tempHours = _config.GetValue("Retention:TempHours", 24);
        var snapshotKeep = _config.GetValue("Snapshots:KeepPerTemplate", 60);
        var snapshotMonths = _config.GetValue("Snapshots:KeepMonths", 24);

        var now = DateTime.Now;
        foreach (var tenant in _registry.Tenants)
        {
            var paths = _registry.PathsFor(tenant.Id);
            var reports = Purge(paths.ReportsDir, now.AddDays(-reportDays));
            var uploads = Purge(paths.UploadsDir, now.AddDays(-uploadDays));
            var temp = Purge(paths.TempDir, now.AddHours(-tempHours));
            var jobs = _registry.JobsFor(tenant.Id).RemoveOlderThan(now.AddDays(-jobDays));
            var snapshots = _registry.SnapshotsFor(tenant.Id).Trim(snapshotKeep, snapshotMonths);

            if (reports + uploads + temp + jobs + snapshots > 0)
            {
                _logger.LogInformation(
                    "Cleaned tenant {TenantId}: {Reports} reports, {Uploads} uploads, {Temp} temp files, {Jobs} jobs, {Snapshots} snapshots",
                    tenant.Id, reports, uploads, temp, jobs, snapshots);
            }
        }
    }

    private static int Purge(string directory, DateTime cutoff)
    {
        if (!Directory.Exists(directory)) return 0;
        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(directory))
        {
            try
            {
                var info = new FileInfo(file);
                if (info.LastWriteTime >= cutoff) continue;
                info.Delete();
                removed++;
            }
            catch
            {
                // Locked files are retried on the next sweep.
            }
        }
        return removed;
    }
}
