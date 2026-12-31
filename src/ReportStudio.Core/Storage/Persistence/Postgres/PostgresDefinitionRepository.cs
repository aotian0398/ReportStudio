using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;
using ReportStudio.Models;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>
/// Definitions in PostgreSQL: one row per (tenant, kind, id) with the document in a jsonb
/// column and the envelope lifted into real columns so it can be indexed and versioned.
/// Version history and the audit log live in <c>definition_history</c> and <c>audit_log</c>.
/// </summary>
public sealed class PostgresDefinitionRepository : IDefinitionRepository
{
    private const string UpsertDefinition = """
        insert into definition (tenant_id, kind, id, name, project, version, schema_version, updated_at, body)
        values (@tenant, @kind, @id, @name, @project, @version, @schema_version, @updated_at, @body)
        on conflict (tenant_id, kind, id) do update set
            name           = excluded.name,
            project        = excluded.project,
            version        = excluded.version,
            schema_version = excluded.schema_version,
            updated_at     = excluded.updated_at,
            body           = excluded.body
        """;

    private readonly PostgresDatabase _db;
    private readonly string _tenantId;

    public PostgresDefinitionRepository(PostgresDatabase db, string tenantId)
    {
        _db = db;
        _tenantId = tenantId;
    }

    public IReadOnlyList<DefinitionDocument> LoadAll()
    {
        var documents = new List<DefinitionDocument>();
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select kind, id, name, project, version, schema_version, updated_at, body::text " +
            "from definition where tenant_id = @tenant order by kind, name, id", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!Enum.TryParse<DefinitionKind>(reader.GetString(0), ignoreCase: true, out var kind)) continue;

            JsonNode body;
            try
            {
                body = JsonNode.Parse(reader.GetString(7)) ?? new JsonObject();
            }
            catch (JsonException)
            {
                continue; // A malformed document must not break the whole tenant.
            }

            var schemaVersion = reader.GetInt32(5);
            documents.Add(new DefinitionDocument(
                kind,
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                schemaVersion < DefinitionSchema.InitialVersion ? DefinitionSchema.InitialVersion : schemaVersion,
                PostgresDatabase.FromDb(reader.GetDateTime(6)),
                body));
        }
        return documents;
    }

    public void Save(DefinitionDocument document)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(UpsertDefinition, connection);
        AddParameters(command, _tenantId, document);
        command.ExecuteNonQuery();
    }

    public void Delete(DefinitionKind kind, string id)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "delete from definition where tenant_id = @tenant and kind = @kind and id = @id", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@kind", kind.ToString());
        command.Parameters.AddWithValue("@id", id);
        command.ExecuteNonQuery();
    }

    public void SaveAll(IReadOnlyList<DefinitionDocument> documents)
    {
        if (documents.Count == 0) return;
        using var connection = _db.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var document in documents)
        {
            using var command = new NpgsqlCommand(UpsertDefinition, connection, transaction);
            AddParameters(command, _tenantId, document);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    // ---------------------------------------------------------------- governance

    public IReadOnlyList<DefinitionHistoryEntry> LoadHistory(DefinitionKind kind, string id)
    {
        var entries = new List<DefinitionHistoryEntry>();
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select version, saved_at, actor, action, body::text from definition_history " +
            "where tenant_id = @tenant and kind = @kind and id = @id order by version desc", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@kind", kind.ToString());
        command.Parameters.AddWithValue("@id", id);

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            JsonNode body;
            try
            {
                body = JsonNode.Parse(reader.GetString(4)) ?? new JsonObject();
            }
            catch (JsonException)
            {
                continue;
            }
            entries.Add(new DefinitionHistoryEntry(
                kind,
                id,
                reader.GetInt32(0),
                PostgresDatabase.FromDb(reader.GetDateTime(1)),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                body));
        }
        return entries;
    }

    public void AppendHistory(DefinitionHistoryEntry entry)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "insert into definition_history (tenant_id, kind, id, version, saved_at, actor, action, body) " +
            "values (@tenant, @kind, @id, @version, @saved_at, @actor, @action, @body) " +
            "on conflict (tenant_id, kind, id, version) do update set " +
            "saved_at = excluded.saved_at, actor = excluded.actor, action = excluded.action, body = excluded.body",
            connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@kind", entry.Kind.ToString());
        command.Parameters.AddWithValue("@id", entry.Id);
        command.Parameters.AddWithValue("@version", entry.Version);
        command.Parameters.AddWithValue("@saved_at", PostgresDatabase.ToDb(entry.SavedAt));
        command.Parameters.Add(new NpgsqlParameter("@actor", NpgsqlDbType.Text)
        {
            Value = (object?)entry.Actor ?? DBNull.Value
        });
        command.Parameters.AddWithValue("@action", entry.Action);
        command.Parameters.Add(new NpgsqlParameter("@body", NpgsqlDbType.Jsonb)
        {
            Value = entry.Body.ToJsonString(Json.Options)
        });
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<AuditEntry> LoadAudit(int limit)
    {
        var entries = new List<AuditEntry>();
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select id, at, actor, actor_role, action, kind, entity_id, entity_name, project, changes::text " +
            "from audit_log where tenant_id = @tenant order by at desc, id desc limit @limit", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@limit", Math.Max(1, limit));

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            DefinitionKind? kind = null;
            if (!reader.IsDBNull(5) && Enum.TryParse<DefinitionKind>(reader.GetString(5), ignoreCase: true, out var parsed))
                kind = parsed;

            IReadOnlyList<AuditChange> changes = Array.Empty<AuditChange>();
            if (!reader.IsDBNull(9))
            {
                try
                {
                    changes = JsonSerializer.Deserialize<List<AuditChange>>(reader.GetString(9), Json.Options)
                              ?? new List<AuditChange>();
                }
                catch (JsonException)
                {
                    changes = Array.Empty<AuditChange>();
                }
            }

            entries.Add(new AuditEntry(
                reader.GetString(0),
                PostgresDatabase.FromDb(reader.GetDateTime(1)),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4),
                kind,
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                changes));
        }
        return entries;
    }

    public void AppendAudit(AuditEntry entry)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "insert into audit_log (tenant_id, id, at, actor, actor_role, action, kind, entity_id, entity_name, project, changes) " +
            "values (@tenant, @id, @at, @actor, @actor_role, @action, @kind, @entity_id, @entity_name, @project, @changes) " +
            "on conflict (tenant_id, id) do nothing",
            connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@id", entry.Id);
        command.Parameters.AddWithValue("@at", PostgresDatabase.ToDb(entry.At));
        command.Parameters.Add(new NpgsqlParameter("@actor", NpgsqlDbType.Text) { Value = (object?)entry.Actor ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("@actor_role", NpgsqlDbType.Text) { Value = (object?)entry.ActorRole ?? DBNull.Value });
        command.Parameters.AddWithValue("@action", entry.Action);
        command.Parameters.Add(new NpgsqlParameter("@kind", NpgsqlDbType.Text) { Value = (object?)entry.Kind?.ToString() ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("@entity_id", NpgsqlDbType.Text) { Value = (object?)entry.EntityId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("@entity_name", NpgsqlDbType.Text) { Value = (object?)entry.EntityName ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("@project", NpgsqlDbType.Text) { Value = (object?)entry.Project ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("@changes", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(entry.Changes, Json.Options)
        });
        command.ExecuteNonQuery();
    }

    private static void AddParameters(NpgsqlCommand command, string tenantId, DefinitionDocument document)
    {
        command.Parameters.AddWithValue("@tenant", tenantId);
        command.Parameters.AddWithValue("@kind", document.Kind.ToString());
        command.Parameters.AddWithValue("@id", document.Id);
        command.Parameters.AddWithValue("@name", document.Name);
        command.Parameters.AddWithValue("@project", document.Project);
        command.Parameters.AddWithValue("@version", document.Version);
        command.Parameters.AddWithValue("@schema_version", document.SchemaVersion <= 0
            ? DefinitionSchema.InitialVersion
            : document.SchemaVersion);
        command.Parameters.AddWithValue("@updated_at", PostgresDatabase.ToDb(document.UpdatedAt));
        command.Parameters.Add(new NpgsqlParameter("@body", NpgsqlDbType.Jsonb)
        {
            Value = document.ToJsonObject().ToJsonString(Json.Options)
        });
    }
}
