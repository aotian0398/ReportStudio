using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>
/// Definitions in PostgreSQL: one row per (tenant, kind, id) with the document in a jsonb
/// column and the envelope lifted into real columns so it can be indexed and versioned.
/// </summary>
public sealed class PostgresDefinitionRepository : IDefinitionRepository
{
    private const string UpsertDefinition = """
        insert into definition (tenant_id, kind, id, name, project, version, updated_at, body)
        values (@tenant, @kind, @id, @name, @project, @version, @updated_at, @body)
        on conflict (tenant_id, kind, id) do update set
            name       = excluded.name,
            project    = excluded.project,
            version    = excluded.version,
            updated_at = excluded.updated_at,
            body       = excluded.body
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
            "select kind, id, name, project, version, updated_at, body::text " +
            "from definition where tenant_id = @tenant order by kind, name, id", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!Enum.TryParse<DefinitionKind>(reader.GetString(0), ignoreCase: true, out var kind)) continue;

            JsonNode body;
            try
            {
                body = JsonNode.Parse(reader.GetString(6)) ?? new JsonObject();
            }
            catch (JsonException)
            {
                continue; // A malformed document must not break the whole tenant.
            }

            documents.Add(new DefinitionDocument(
                kind,
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                PostgresDatabase.FromDb(reader.GetDateTime(5)),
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

    private static void AddParameters(NpgsqlCommand command, string tenantId, DefinitionDocument document)
    {
        command.Parameters.AddWithValue("@tenant", tenantId);
        command.Parameters.AddWithValue("@kind", document.Kind.ToString());
        command.Parameters.AddWithValue("@id", document.Id);
        command.Parameters.AddWithValue("@name", document.Name);
        command.Parameters.AddWithValue("@project", document.Project);
        command.Parameters.AddWithValue("@version", document.Version);
        command.Parameters.AddWithValue("@updated_at", PostgresDatabase.ToDb(document.UpdatedAt));
        command.Parameters.Add(new NpgsqlParameter("@body", NpgsqlDbType.Jsonb)
        {
            Value = document.ToJsonObject().ToJsonString(Json.Options)
        });
    }
}
