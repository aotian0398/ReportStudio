using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using ReportStudio.Agent;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>
/// Workspace AI skills in PostgreSQL: one row per (tenant, skill id) with the full skill in a
/// JSONB body so every instance sees the same skills and prompt guidance immediately.
/// </summary>
public sealed class PostgresAgentSkillStore : IAgentSkillStore
{
    private const string Upsert = """
        insert into agent_skill (tenant_id, id, name, project, enabled, updated_at, body)
        values (@tenant, @id, @name, @project, @enabled, @updated_at, @body)
        on conflict (tenant_id, id) do update set
            name       = excluded.name,
            project    = excluded.project,
            enabled    = excluded.enabled,
            updated_at = excluded.updated_at,
            body       = excluded.body
        """;

    private readonly PostgresDatabase _db;
    private readonly string _tenantId;

    public PostgresAgentSkillStore(PostgresDatabase db, string tenantId)
    {
        _db = db;
        _tenantId = tenantId;
    }

    public IReadOnlyList<AgentSkill> List()
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select body::text from agent_skill where tenant_id = @tenant order by updated_at desc, id",
            connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        using var reader = command.ExecuteReader();
        var items = new List<AgentSkill>();
        while (reader.Read())
        {
            try
            {
                var skill = JsonSerializer.Deserialize<AgentSkill>(reader.GetString(0), AgentJson.Options);
                if (skill is not null) items.Add(skill);
            }
            catch (JsonException)
            {
                // One corrupt skill row must not break the assistant page.
            }
        }
        return items;
    }

    public AgentSkill? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return List().FirstOrDefault(skill => string.Equals(skill.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public AgentSkill Save(AgentSkill skill)
    {
        if (skill is null) throw new ArgumentNullException(nameof(skill));
        if (string.IsNullOrWhiteSpace(skill.Id)) throw new ArgumentException("技能 ID 不能为空", nameof(skill));

        using var connection = _db.Open();
        using var command = new NpgsqlCommand(Upsert, connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@id", skill.Id);
        command.Parameters.AddWithValue("@name", skill.Name ?? "");
        command.Parameters.AddWithValue("@project", skill.Project ?? "");
        command.Parameters.AddWithValue("@enabled", skill.Enabled);
        command.Parameters.AddWithValue("@updated_at", PostgresDatabase.ToDb(skill.UpdatedAt));
        command.Parameters.Add(new NpgsqlParameter("@body", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(skill, AgentJson.Options)
        });
        command.ExecuteNonQuery();
        return skill;
    }

    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "delete from agent_skill where tenant_id = @tenant and id = @id", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@id", id);
        return command.ExecuteNonQuery() > 0;
    }
}
