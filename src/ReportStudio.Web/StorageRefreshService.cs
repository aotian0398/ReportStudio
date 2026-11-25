using ReportStudio.Tenancy;

namespace ReportStudio;

/// <summary>
/// Multi-instance cache refresh (PostgreSQL backend only).
/// <para>
/// Tenants and accounts live in the database and whichever instance handled the request
/// wrote them. Every instance keeps an in-memory copy for the request hot path (API-key
/// hashing, membership checks), so it re-reads the repository on an interval: a user
/// registered or disabled on one node becomes visible on the others within
/// <c>Storage:RefreshSeconds</c>.
/// </para>
/// </summary>
public sealed class StorageRefreshService : BackgroundService
{
    private readonly TenantRegistry _tenants;
    private readonly PlatformUserStore _users;
    private readonly TimeSpan _interval;
    private readonly ILogger<StorageRefreshService> _logger;

    public StorageRefreshService(TenantRegistry tenants, PlatformUserStore users, IConfiguration config,
        ILogger<StorageRefreshService> logger)
    {
        _tenants = tenants;
        _users = users;
        _interval = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Storage:RefreshSeconds", 15), 1, 600));
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    _tenants.ReloadFromRepository();
                    _users.ReloadFromRepository();
                    // Definitions too: another instance may have edited a datasource, metric,
                    // table, template or dashboard.
                    _tenants.ReloadStores();
                }
                catch (Exception ex)
                {
                    // Keep the previous snapshot: a transient database error must not empty the cache.
                    _logger.LogWarning(ex, "Refreshing tenants/users from the storage backend failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Host is shutting down.
        }
    }
}
