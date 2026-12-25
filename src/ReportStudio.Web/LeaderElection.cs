using Npgsql;
using ReportStudio.Storage.Persistence.Postgres;

namespace ReportStudio;

/// <summary>
/// Enterprise singleton-worker lease. With the PostgreSQL backend exactly one live instance
/// holds a session-level advisory lock and runs singleton background sweeps (schedules, alerts,
/// cleanup, extract prewarm, queue monitor). If that instance dies or loses its database
/// connection the lock is released automatically and another node acquires it.
/// With the JSON backend there is only one process, so it is always the leader.
/// </summary>
public sealed class LeaderElection : BackgroundService
{
    // Arbitrary constant shared by all ReportStudio instances using the same database.
    private const long AdvisoryLockKey = 0x5253_5455_4449_4F00L;
    private readonly PostgresDatabase? _database;
    private readonly ILogger<LeaderElection> _logger;
    private volatile bool _leader;

    public LeaderElection(PostgresDatabase? database, ILogger<LeaderElection> logger)
    {
        _database = database;
        _logger = logger;
    }

    /// <summary>True on the single instance allowed to run singleton background workers.</summary>
    public bool IsLeader => _database is null || _leader;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_database is null)
        {
            _leader = true;
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            NpgsqlConnection? connection = null;
            try
            {
                connection = _database.Open();
                await using (var acquire = new NpgsqlCommand("select pg_try_advisory_lock(@key)", connection))
                {
                    acquire.Parameters.AddWithValue("key", AdvisoryLockKey);
                    _leader = await acquire.ExecuteScalarAsync(stoppingToken) is true;
                }

                if (_leader)
                {
                    _logger.LogInformation("Acquired singleton worker lease (PostgreSQL advisory lock)");
                    while (!stoppingToken.IsCancellationRequested)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                        await using var heartbeat = new NpgsqlCommand("select 1", connection);
                        await heartbeat.ExecuteScalarAsync(stoppingToken);
                    }
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _leader = false;
                _logger.LogWarning(ex, "Leader election connection failed; retrying");
            }
            finally
            {
                _leader = false;
                try { connection?.Dispose(); } catch { /* best effort */ }
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
        _leader = false;
    }
}
