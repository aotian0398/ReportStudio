using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using ReportStudio.Agent;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>
/// Per-account AI conversation history in PostgreSQL: one row per (tenant, platform user).
/// The full conversation (messages, tool traces and draft/result cards) is stored as JSONB so
/// every instance sees the same history immediately.
/// </summary>
public sealed class PostgresAgentConversationStore : IAgentConversationStore
{
    private const string Upsert = """
        insert into agent_conversation (tenant_id, user_id, session_id, updated_at, body)
        values (@tenant, @user, @session_id, @updated_at, @body)
        on conflict (tenant_id, user_id) do update set
            session_id = excluded.session_id,
            updated_at = excluded.updated_at,
            body       = excluded.body
        """;

    private readonly PostgresDatabase _db;
    private readonly string _tenantId;

    public PostgresAgentConversationStore(PostgresDatabase db, string tenantId)
    {
        _db = db;
        _tenantId = tenantId;
    }

    public AgentConversation? Load(string userId)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select session_id, updated_at, body::text from agent_conversation where tenant_id = @tenant and user_id = @user",
            connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@user", userId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        try
        {
            var conversation = JsonSerializer.Deserialize<AgentConversation>(reader.GetString(2), AgentJson.Options)
                               ?? new AgentConversation();
            conversation.SessionId = reader.GetString(0);
            conversation.UpdatedAt = PostgresDatabase.FromDb(reader.GetDateTime(1));
            conversation.Messages ??= new List<AgentConversationMessage>();
            return conversation;
        }
        catch (JsonException)
        {
            return null; // A corrupt history row must not break the chat page.
        }
    }

    public void Save(string userId, AgentConversation conversation)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(Upsert, connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@user", userId);
        command.Parameters.AddWithValue("@session_id", conversation.SessionId ?? "");
        command.Parameters.AddWithValue("@updated_at", PostgresDatabase.ToDb(conversation.UpdatedAt));
        command.Parameters.Add(new NpgsqlParameter("@body", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(conversation, AgentJson.Options)
        });
        command.ExecuteNonQuery();
    }

    public void Delete(string userId)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "delete from agent_conversation where tenant_id = @tenant and user_id = @user", connection);
        command.Parameters.AddWithValue("@tenant", _tenantId);
        command.Parameters.AddWithValue("@user", userId);
        command.ExecuteNonQuery();
    }
}
