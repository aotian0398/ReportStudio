using Npgsql;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>
/// Multi-instance render queue backed by the <c>render_job</c> table.
/// <para>
/// Claiming uses <c>SELECT ... FOR UPDATE SKIP LOCKED</c>, so two workers polling at the same
/// moment always get different jobs (or no job) — never the same one. No job is lost when an
/// instance dies mid-render: the row stays <c>running</c> with a <c>claimed_by</c> stamp and
/// <see cref="RecoverStale"/> puts it back in the queue.
/// </para>
/// </summary>
public sealed class PostgresJobQueue : IJobQueue, IJobQueueStats
{
    private const string ClaimSql = """
        with next as (
            select tenant_id, id
            from render_job
            where status = 'queued'
            order by created_at
            for update skip locked
            limit 1
        )
        update render_job as job
        set status     = 'running',
            started_at = now(),
            updated_at = now(),
            claimed_by = @worker
        from next
        where job.tenant_id = next.tenant_id and job.id = next.id
        returning job.tenant_id, job.id
        """;

    private readonly PostgresDatabase _db;
    private readonly TimeSpan _pollInterval;
    private readonly string _workerId;

    public PostgresJobQueue(PostgresDatabase db, TimeSpan? pollInterval = null, string? workerId = null)
    {
        _db = db;
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(500);
        _workerId = string.IsNullOrWhiteSpace(workerId)
            ? $"{Environment.MachineName}/{Environment.ProcessId}"
            : workerId.Trim();
    }

    /// <summary>Identifies this instance in <c>render_job.claimed_by</c>, for ops and logs.</summary>
    public string WorkerId => _workerId;

    /// <summary>The job row is already persisted with status queued; claiming finds it.</summary>
    public void Enqueue(string tenantId, string jobId)
    {
        // Nothing to do: the queue is the table, and the caller saved the job before enqueueing.
    }

    public async Task<QueuedJob?> DequeueAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var claim = await TryClaimAsync(ct).ConfigureAwait(false);
            if (claim is not null) return claim;
            await Task.Delay(_pollInterval, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Claims one queued job, or null when the queue is empty right now (used by tests).</summary>
    public QueuedJob? TryClaim()
    {
        using var connection = _db.Open();
        using var command = CreateClaimCommand(connection);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new QueuedJob(reader.GetString(0), reader.GetString(1)) : null;
    }

    private async Task<QueuedJob?> TryClaimAsync(CancellationToken ct)
    {
        using var connection = await _db.OpenAsync(ct).ConfigureAwait(false);
        using var command = CreateClaimCommand(connection);
        using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new QueuedJob(reader.GetString(0), reader.GetString(1))
            : null;
    }

    private NpgsqlCommand CreateClaimCommand(NpgsqlConnection connection)
    {
        var command = new NpgsqlCommand(ClaimSql, connection);
        if (_db.CommandTimeoutSeconds > 0) command.CommandTimeout = _db.CommandTimeoutSeconds;
        command.Parameters.AddWithValue("@worker", _workerId);
        return command;
    }

    /// <summary>Puts jobs stuck in running (worker crashed) back in the queue.</summary>
    public int RecoverStale(TimeSpan olderThan)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "update render_job set status = 'queued', started_at = null, claimed_by = null, updated_at = now() " +
            "where status = 'running' and coalesce(started_at, updated_at, created_at) < @cutoff", connection);
        if (_db.CommandTimeoutSeconds > 0) command.CommandTimeout = _db.CommandTimeoutSeconds;
        command.Parameters.AddWithValue("@cutoff", PostgresDatabase.ToDb(DateTime.Now - olderThan));
        return command.ExecuteNonQuery();
    }

    public JobQueueDepth Depth()
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select count(*) filter (where status = 'queued')::int, " +
            "       count(*) filter (where status = 'running')::int, " +
            "       min(created_at) filter (where status = 'queued') " +
            "from render_job", connection);
        if (_db.CommandTimeoutSeconds > 0) command.CommandTimeout = _db.CommandTimeoutSeconds;

        using var reader = command.ExecuteReader();
        if (!reader.Read()) return new JobQueueDepth(0, 0, null);
        return new JobQueueDepth(
            reader.GetInt32(0),
            reader.GetInt32(1),
            reader.IsDBNull(2) ? null : PostgresDatabase.FromDb(reader.GetDateTime(2)));
    }
}
