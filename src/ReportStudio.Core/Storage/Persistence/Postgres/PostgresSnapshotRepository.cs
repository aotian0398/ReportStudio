using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using ReportStudio.Tenancy;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>
/// Snapshots in PostgreSQL: period columns for lookups, gzip JSON in <c>payload bytea</c>
/// (same bytes the file backend writes, so the two stay interchangeable).
/// </summary>
public sealed class PostgresSnapshotRepository : ISnapshotRepository
{
    private const string UpsertSnapshot = """
        insert into snapshot (tenant_id, id, template_id, template_name, job_id,
                              period_key, period_start, period_end, granularity, created_at,
                              row_security_role, payload)
        values (@tenant, @id, @template, @template_name, @job,
                @period_key, @period_start, @period_end, @granularity, @created_at,
                @row_security_role, @payload)
        on conflict (tenant_id, id) do update set
            template_id   = excluded.template_id,
            template_name = excluded.template_name,
            job_id        = excluded.job_id,
            period_key    = excluded.period_key,
            period_start  = excluded.period_start,
            period_end    = excluded.period_end,
            granularity   = excluded.granularity,
            created_at    = excluded.created_at,
            row_security_role = excluded.row_security_role,
            payload       = excluded.payload
        """;

    private readonly PostgresDatabase _db;
    private readonly string _tenantId;

    public PostgresSnapshotRepository(PostgresDatabase db, string tenantId)
    {
        _db = db;
        _tenantId = tenantId;
    }

    public IReadOnlyList<SnapshotIndexEntry> List(string? templateId)
    {
        var entries = new List<SnapshotIndexEntry>();
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select id, template_id, template_name, job_id, period_key, period_start, period_end, granularity, created_at, row_security_role " +
            "from snapshot where tenant_id = @tenant and (@template is null or template_id = @template) " +
            "order by created_at desc", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.Add(new NpgsqlParameter("@template", NpgsqlDbType.Text)
        {
            Value = (object?)templateId ?? DBNull.Value
        });

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new SnapshotIndexEntry
            {
                Id = reader.GetString(0),
                TemplateId = reader.GetString(1),
                TemplateName = reader.GetString(2),
                JobId = reader.IsDBNull(3) ? null : reader.GetString(3),
                PeriodKey = reader.GetString(4),
                PeriodStart = reader.IsDBNull(5) ? null : reader.GetDateTime(5),
                PeriodEnd = reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                Granularity = reader.GetString(7),
                CreatedAt = PostgresDatabase.FromDb(reader.GetDateTime(8)),
                RowSecurityRole = reader.IsDBNull(9) ? null : reader.GetString(9)
            });
        }
        return entries;
    }

    public ReportSnapshot? Get(string id)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select payload from snapshot where tenant_id = @tenant and id = @id", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@id", id);
        if (command.ExecuteScalar() is not byte[] payload) return null;

        try
        {
            using var gzip = new GZipStream(new MemoryStream(payload), CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            var snapshot = JsonSerializer.Deserialize<ReportSnapshot>(reader.ReadToEnd(), Json.Options);
            if (snapshot is null) return null;
            SnapshotNormalizer.Normalize(snapshot);
            return snapshot;
        }
        catch (Exception)
        {
            return null; // A corrupt payload must not break rendering.
        }
    }

    public void Save(ReportSnapshot snapshot)
    {
        SnapshotNormalizer.Prepare(snapshot);

        using var connection = _db.Open();
        using var command = new NpgsqlCommand(UpsertSnapshot, connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@id", snapshot.Id);
        command.Parameters.AddWithValue("@template", snapshot.TemplateId);
        command.Parameters.AddWithValue("@template_name", snapshot.TemplateName);
        command.Parameters.AddWithValue("@job", (object?)snapshot.JobId ?? DBNull.Value);
        command.Parameters.AddWithValue("@period_key", snapshot.Period.Key);
        command.Parameters.AddWithValue("@period_start",
            snapshot.Period.Start is null ? DBNull.Value : snapshot.Period.Start.Value.Date);
        command.Parameters.AddWithValue("@period_end",
            snapshot.Period.End is null ? DBNull.Value : snapshot.Period.End.Value.Date);
        command.Parameters.AddWithValue("@granularity", snapshot.Period.Granularity);
        command.Parameters.AddWithValue("@created_at", PostgresDatabase.ToDb(snapshot.CreatedAt));
        command.Parameters.AddWithValue("@row_security_role",
            (object?)snapshot.RowSecurityRole ?? DBNull.Value);
        command.Parameters.AddWithValue("@payload", Compress(snapshot));
        command.ExecuteNonQuery();
    }

    public int Trim(int keepPerTemplate, int keepMonths)
    {
        var cutoff = DateTime.Now.AddMonths(-Math.Max(keepMonths, 1));
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in List(null).GroupBy(e => e.TemplateId, StringComparer.OrdinalIgnoreCase))
            foreach (var entry in group.OrderByDescending(e => e.CreatedAt).Take(Math.Max(keepPerTemplate, 1)))
                keep.Add(entry.Id);

        var drop = List(null)
            .Where(entry => !keep.Contains(entry.Id) || entry.CreatedAt < cutoff)
            .Select(entry => entry.Id)
            .ToList();
        if (drop.Count == 0) return 0;

        using var connection = _db.Open();
        using var transaction = connection.BeginTransaction();
        var removed = 0;
        foreach (var id in drop)
        {
            using var command = new NpgsqlCommand(
                "delete from snapshot where tenant_id = @tenant and id = @id", connection, transaction);
            command.Parameters.AddWithValue("@tenant", _tenantId);
            command.Parameters.AddWithValue("@id", id);
            removed += command.ExecuteNonQuery();
        }
        transaction.Commit();
        return removed;
    }

    private static byte[] Compress(ReportSnapshot snapshot)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        using (var writer = new StreamWriter(gzip, new UTF8Encoding(false)))
        {
            writer.Write(JsonSerializer.Serialize(snapshot, Json.Options));
        }
        return buffer.ToArray();
    }
}
