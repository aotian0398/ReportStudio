using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using ReportStudio.Tenancy;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>
/// Render jobs in PostgreSQL. The queue columns (<c>status</c>, <c>created_at</c>) are real
/// columns so they can be indexed and claimed with <c>FOR UPDATE SKIP LOCKED</c>; the rest of
/// the job lives in <c>body jsonb</c>.
/// </summary>
public sealed class PostgresJobRepository : IJobRepository
{
    private const int MaxJobs = 200;

    private const string UpsertJob = """
        insert into render_job (tenant_id, id, template_id, status, created_at, updated_at, started_at, finished_at, claimed_by, body)
        values (@tenant, @id, @template, @status, @created_at, @updated_at, @started_at, @finished_at, @claimed_by, @body)
        on conflict (tenant_id, id) do update set
            template_id = excluded.template_id,
            status      = excluded.status,
            created_at  = excluded.created_at,
            updated_at  = excluded.updated_at,
            started_at  = excluded.started_at,
            finished_at = excluded.finished_at,
            claimed_by  = excluded.claimed_by,
            body        = excluded.body
        """;

    private readonly PostgresDatabase _db;
    private readonly string _tenantId;

    public PostgresJobRepository(PostgresDatabase db, string tenantId)
    {
        _db = db;
        _tenantId = tenantId;
    }

    public IReadOnlyList<RenderJob> Load()
    {
        var jobs = new List<RenderJob>();
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select status, started_at, finished_at, claimed_by, body::text from render_job where tenant_id = @tenant " +
            "order by created_at desc limit @limit", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@limit", MaxJobs);

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var job = Parse(reader);
            if (job is not null) jobs.Add(job);
        }
        return jobs;
    }

    public RenderJob? Get(string id)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select status, started_at, finished_at, claimed_by, body::text from render_job where tenant_id = @tenant and id = @id",
            connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Parse(reader) : null;
    }

    public void Save(RenderJob job)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(UpsertJob, connection);
        AddParameters(command, _tenantId, job);
        command.ExecuteNonQuery();
    }

    public void SaveAll(IReadOnlyList<RenderJob> jobs)
    {
        if (jobs.Count == 0) return;
        using var connection = _db.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var job in jobs)
        {
            using var command = new NpgsqlCommand(UpsertJob, connection, transaction);
            AddParameters(command, _tenantId, job);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public int DeleteFinishedBefore(DateTime cutoff)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "delete from render_job where tenant_id = @tenant and created_at < @cutoff and status in ('succeeded', 'failed')",
            connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@cutoff", PostgresDatabase.ToDb(cutoff));
        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// The queue keeps <c>status</c> / timestamps in real columns, so they win over the
    /// copy inside the body (a job claimed by another instance must read as running here).
    /// </summary>
    private static RenderJob? Parse(NpgsqlDataReader reader)
    {
        RenderJob? job;
        try
        {
            job = JsonSerializer.Deserialize<RenderJob>(reader.GetString(4), Json.Options);
        }
        catch (JsonException)
        {
            return null;
        }
        if (job is null) return null;

        job.Status = reader.GetString(0);
        job.StartedAt = reader.IsDBNull(1) ? null : PostgresDatabase.FromDb(reader.GetDateTime(1));
        job.FinishedAt = reader.IsDBNull(2) ? null : PostgresDatabase.FromDb(reader.GetDateTime(2));
        job.ClaimedBy = reader.IsDBNull(3) ? null : reader.GetString(3);
        return job;
    }

    private static void AddParameters(NpgsqlCommand command, string tenantId, RenderJob job)
    {
        command.Parameters.AddWithValue("@tenant", tenantId);
        command.Parameters.AddWithValue("@id", job.Id);
        command.Parameters.AddWithValue("@template", job.TemplateId);
        command.Parameters.AddWithValue("@status", job.Status);
        command.Parameters.AddWithValue("@created_at", PostgresDatabase.ToDb(job.CreatedAt));
        command.Parameters.AddWithValue("@updated_at", PostgresDatabase.ToDb(job.FinishedAt ?? job.StartedAt ?? job.CreatedAt));
        command.Parameters.AddWithValue("@started_at", job.StartedAt is null ? DBNull.Value : PostgresDatabase.ToDb(job.StartedAt.Value));
        command.Parameters.AddWithValue("@finished_at", job.FinishedAt is null ? DBNull.Value : PostgresDatabase.ToDb(job.FinishedAt.Value));
        command.Parameters.AddWithValue("@claimed_by", (object?)job.ClaimedBy ?? DBNull.Value);
        command.Parameters.Add(new NpgsqlParameter("@body", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(job, Json.Options)
        });
    }
}
