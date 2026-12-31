using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio;

/// <summary>Deletes expired reports, uploads, temp files and job history once an hour.</summary>
public sealed class CleanupService : BackgroundService
{
    private readonly TenantRegistry _registry;
    private readonly IConfiguration _config;
    private readonly ILogger<CleanupService> _logger;
    private readonly LeaderElection? _leader;

    public CleanupService(TenantRegistry registry, IConfiguration config, ILogger<CleanupService> logger,
        LeaderElection? leader = null)
    {
        _registry = registry;
        _config = config;
        _logger = logger;
        _leader = leader;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the host finish starting before the first sweep.
        try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            if (_leader?.IsLeader == false)
                _logger.LogDebug("Cleanup sweep skipped: this instance is not the singleton leader");
            else
            {
                try { Sweep(); }
                catch (Exception ex) { _logger.LogError(ex, "Cleanup sweep failed"); }
            }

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
        var extractDays = _config.GetValue("Retention:ExtractDays", 30);
        var snapshotKeep = _config.GetValue("Snapshots:KeepPerTemplate", 60);
        var snapshotMonths = _config.GetValue("Snapshots:KeepMonths", 24);
        var sharedDefinitions = (_config["Storage:Provider"] ?? "json").Trim().ToLowerInvariant()
            is "postgres" or "postgresql";

        var now = DateTime.Now;
        foreach (var tenant in _registry.Tenants)
        {
            var blobs = _registry.BlobsFor(tenant.Id);
            var reports = RetentionPolicy.Purge(blobs, BlobArea.Report, now.AddDays(-reportDays)).Removed;

            // Uploads are datasource inputs: only orphaned ones may be deleted.
            // With PostgreSQL another instance may have just created the datasource that
            // references a file, so refresh the definitions before deciding what is an orphan.
            // If the refresh fails the cached list may be stale: leave uploads untouched this sweep.
            var store = _registry.StoreFor(tenant.Id);
            var definitionsFresh = true;
            if (sharedDefinitions)
            {
                try { store.Reload(); }
                catch (Exception ex)
                {
                    definitionsFresh = false;
                    _logger.LogWarning(ex,
                        "Skipping upload cleanup for tenant {TenantId}: definitions could not be refreshed", tenant.Id);
                }
            }

            var uploads = new PurgeResult(0, 0);
            if (definitionsFresh)
            {
                var keepUploads = RetentionPolicy.ReferencedUploads(store, _registry.DataFilesFor(tenant.Id));
                uploads = RetentionPolicy.Purge(blobs, BlobArea.Upload, now.AddDays(-uploadDays), keepUploads);
            }

            var temp = RetentionPolicy.Purge(blobs, BlobArea.Temp, now.AddHours(-tempHours)).Removed;
            var paths = _registry.PathsFor(tenant.Id);
            var extracts = PurgeExtracts(paths.ExtractsDir, now.AddDays(-extractDays));
            var extractTemp = PurgeDirectory(Path.Combine(paths.ExtractsDir, ".tmp"), now.AddHours(-tempHours), recursive: false);
            var extractSpill = PurgeDirectory(Path.Combine(paths.ExtractsDir, ".duckdb-tmp"), now.AddHours(-tempHours), recursive: true);
            var jobs = _registry.JobsFor(tenant.Id).RemoveOlderThan(now.AddDays(-jobDays));
            var snapshots = _registry.SnapshotsFor(tenant.Id).Trim(snapshotKeep, snapshotMonths);

            if (reports + uploads.Removed + temp + extracts + extractTemp + extractSpill + jobs + snapshots > 0)
            {
                _logger.LogInformation(
                    "Cleaned tenant {TenantId}: {Reports} reports, {Uploads} uploads ({KeptUploads} kept as datasource inputs), {Temp} temp files, {Extracts} extract files, {ExtractTemp} extract temp files, {ExtractSpill} DuckDB spill files, {Jobs} jobs, {Snapshots} snapshots",
                    tenant.Id, reports, uploads.Removed, uploads.Kept, temp, extracts, extractTemp, extractSpill, jobs, snapshots);
            }
        }

        // DuckDB spill files of the process-wide temp directory, left behind by a crashed query.
        var spillDirectory = _config["DuckDb:TempDirectory"];
        if (string.IsNullOrWhiteSpace(spillDirectory))
        {
            var root = Path.GetDirectoryName(_registry.SystemDir);
            if (!string.IsNullOrWhiteSpace(root)) spillDirectory = Path.Combine(root, "tmp", "duckdb");
        }

        if (!string.IsNullOrWhiteSpace(spillDirectory))
        {
            var spill = PurgeDirectory(spillDirectory, now.AddHours(-tempHours), recursive: true);
            if (spill > 0)
                _logger.LogInformation("Cleaned {Spill} DuckDB spill files in {Directory}", spill, spillDirectory);
        }
    }

    /// <summary>Purges flat extract files and complete incremental part directories older than the cutoff.</summary>
    private static int PurgeExtracts(string directory, DateTime cutoff)
    {
        if (!Directory.Exists(directory)) return 0;
        var removed = 0;
        var cutoffUtc = cutoff.ToUniversalTime();
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                var extension = Path.GetExtension(file);
                if (extension is not (".parquet" or ".json")) continue;
                try
                {
                    if (File.GetLastWriteTimeUtc(file) >= cutoffUtc) continue;
                    File.Delete(file);
                    removed++;
                }
                catch { /* in use: next sweep */ }
            }
            foreach (var partDir in Directory.EnumerateDirectories(directory, "*-parts",
                         SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var files = Directory.EnumerateFiles(partDir, "*", SearchOption.AllDirectories).ToList();
                    if (files.Any(file => File.GetLastWriteTimeUtc(file) >= cutoffUtc)) continue;
                    Directory.Delete(partDir, recursive: true);
                    removed += files.Count;
                }
                catch { /* in use: next sweep */ }
            }
        }
        catch
        {
            // A disappearing directory must not fail the whole cleanup sweep.
        }
        return removed;
    }

    private static int PurgeDirectory(string directory, DateTime cutoff, bool recursive)
    {
        if (!Directory.Exists(directory)) return 0;
        var removed = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) >= cutoff.ToUniversalTime()) continue;
                    File.Delete(file);
                    removed++;
                }
                catch
                {
                    // Files in use stay until the next sweep.
                }
            }
        }
        catch
        {
            // A disappearing directory must not fail the whole cleanup sweep.
        }
        return removed;
    }
}
