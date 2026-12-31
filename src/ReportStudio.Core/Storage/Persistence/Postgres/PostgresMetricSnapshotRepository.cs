using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using ReportStudio.Tenancy;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>
/// Metric snapshots in PostgreSQL: filter columns (project, business date, metric ids) plus the
/// gzip JSON payload, the same bytes the file backend writes so the two stay interchangeable.
/// </summary>
public sealed class PostgresMetricSnapshotRepository : IMetricSnapshotRepository
{
    private const string UpsertSnapshot = """
        insert into metric_snapshot (tenant_id, id, project, name, note, as_of, created_at, source,
                                     schedule_id, schedule_name, row_security_role, metric_ids,
                                     metric_count, error_count, payload)
        values (@tenant, @id, @project, @name, @note, @as_of, @created_at, @source,
                @schedule_id, @schedule_name, @row_security_role, @metric_ids,
                @metric_count, @error_count, @payload)
        on conflict (tenant_id, id) do update set
            project           = excluded.project,
            name              = excluded.name,
            note              = excluded.note,
            as_of             = excluded.as_of,
            created_at        = excluded.created_at,
            source            = excluded.source,
            schedule_id       = excluded.schedule_id,
            schedule_name     = excluded.schedule_name,
            row_security_role = excluded.row_security_role,
            metric_ids        = excluded.metric_ids,
            metric_count      = excluded.metric_count,
            error_count       = excluded.error_count,
            payload           = excluded.payload
        """;

    private readonly PostgresDatabase _db;
    private readonly string _tenantId;

    public PostgresMetricSnapshotRepository(PostgresDatabase db, string tenantId)
    {
        _db = db;
        _tenantId = tenantId;
    }

    public IReadOnlyList<MetricSnapshotEntry> List(string? project = null, string? metricId = null,
        DateTime? from = null, DateTime? to = null)
    {
        var entries = new List<MetricSnapshotEntry>();
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select id, project, name, note, as_of, created_at, source, schedule_id, schedule_name, " +
            "row_security_role, metric_ids, metric_count, error_count " +
            "from metric_snapshot where tenant_id = @tenant " +
            "and (@project is null or lower(project) = lower(@project)) " +
            "and (@metric is null or exists (select 1 from unnest(metric_ids) item where lower(item) = lower(@metric))) " +
            "and (@from is null or as_of >= @from) " +
            "and (@to is null or as_of <= @to) " +
            "order by as_of desc, created_at desc", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.Add(new NpgsqlParameter("@project", NpgsqlDbType.Text)
        {
            Value = string.IsNullOrWhiteSpace(project) ? DBNull.Value : project.Trim()
        });
        command.Parameters.Add(new NpgsqlParameter("@metric", NpgsqlDbType.Text)
        {
            Value = string.IsNullOrWhiteSpace(metricId) ? DBNull.Value : metricId.Trim()
        });
        command.Parameters.Add(new NpgsqlParameter("@from", NpgsqlDbType.Date)
        {
            Value = from is null ? DBNull.Value : from.Value.Date
        });
        command.Parameters.Add(new NpgsqlParameter("@to", NpgsqlDbType.Date)
        {
            Value = to is null ? DBNull.Value : to.Value.Date
        });

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new MetricSnapshotEntry
            {
                Id = reader.GetString(0),
                Project = reader.GetString(1),
                Name = reader.GetString(2),
                Note = reader.IsDBNull(3) ? null : reader.GetString(3),
                AsOf = reader.GetDateTime(4).Date,
                CreatedAt = PostgresDatabase.FromDb(reader.GetDateTime(5)),
                Source = reader.GetString(6),
                ScheduleId = reader.IsDBNull(7) ? null : reader.GetString(7),
                ScheduleName = reader.IsDBNull(8) ? null : reader.GetString(8),
                RowSecurityRole = reader.IsDBNull(9) ? null : reader.GetString(9),
                MetricIds = reader.IsDBNull(10) ? new List<string>() : reader.GetFieldValue<string[]>(10).ToList(),
                MetricCount = reader.GetInt32(11),
                ErrorCount = reader.GetInt32(12)
            });
        }
        return entries;
    }

    public MetricSnapshot? Get(string id)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select payload from metric_snapshot where tenant_id = @tenant and id = @id", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@id", id);
        if (command.ExecuteScalar() is not byte[] payload) return null;

        try
        {
            using var gzip = new GZipStream(new MemoryStream(payload), CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            var snapshot = JsonSerializer.Deserialize<MetricSnapshot>(reader.ReadToEnd(), Json.Options);
            if (snapshot is null) return null;
            MetricSnapshotNormalizer.Normalize(snapshot);
            return snapshot;
        }
        catch (Exception)
        {
            return null; // A corrupt payload must not break history or the API.
        }
    }

    public void Save(MetricSnapshot snapshot)
    {
        MetricSnapshotNormalizer.Prepare(snapshot);
        var entry = MetricSnapshotNormalizer.ToEntry(snapshot);

        using var connection = _db.Open();
        using var command = new NpgsqlCommand(UpsertSnapshot, connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@id", snapshot.Id);
        command.Parameters.AddWithValue("@project", snapshot.Project);
        command.Parameters.AddWithValue("@name", snapshot.Name);
        command.Parameters.Add(new NpgsqlParameter("@note", NpgsqlDbType.Text)
        {
            Value = (object?)snapshot.Note ?? DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("@as_of", NpgsqlDbType.Date) { Value = snapshot.AsOf.Date });
        command.Parameters.AddWithValue("@created_at", PostgresDatabase.ToDb(snapshot.CreatedAt));
        command.Parameters.AddWithValue("@source", snapshot.Source);
        command.Parameters.Add(new NpgsqlParameter("@schedule_id", NpgsqlDbType.Text)
        {
            Value = (object?)snapshot.ScheduleId ?? DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("@schedule_name", NpgsqlDbType.Text)
        {
            Value = (object?)snapshot.ScheduleName ?? DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("@row_security_role", NpgsqlDbType.Text)
        {
            Value = (object?)snapshot.RowSecurityRole ?? DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("@metric_ids", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = entry.MetricIds.ToArray()
        });
        command.Parameters.AddWithValue("@metric_count", entry.MetricCount);
        command.Parameters.AddWithValue("@error_count", entry.ErrorCount);
        command.Parameters.AddWithValue("@payload", Compress(snapshot));
        command.ExecuteNonQuery();
    }

    public bool Delete(string id)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "delete from metric_snapshot where tenant_id = @tenant and id = @id", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@id", id);
        return command.ExecuteNonQuery() > 0;
    }

    private static byte[] Compress(MetricSnapshot snapshot)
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
