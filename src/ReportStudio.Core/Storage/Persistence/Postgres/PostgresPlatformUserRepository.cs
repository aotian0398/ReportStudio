using Npgsql;
using ReportStudio.Tenancy;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>Platform accounts in PostgreSQL. Password hashes stay PBKDF2 strings, unchanged.</summary>
public sealed class PostgresPlatformUserRepository : IPlatformUserRepository
{
    private const string UpsertUser = """
        insert into platform_user (id, email, password_hash, role, is_disabled, created_at, default_tenant_id)
        values (@id, @email, @password_hash, @role, @is_disabled, @created_at, @default_tenant_id)
        on conflict (id) do update set
            email             = excluded.email,
            password_hash     = excluded.password_hash,
            role              = excluded.role,
            is_disabled       = excluded.is_disabled,
            created_at        = excluded.created_at,
            default_tenant_id = excluded.default_tenant_id
        """;

    private readonly PostgresDatabase _db;

    public PostgresPlatformUserRepository(PostgresDatabase db) => _db = db;

    public IReadOnlyList<PlatformUser> Load()
    {
        var users = new List<PlatformUser>();
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(
            "select id, email, password_hash, role, is_disabled, created_at, default_tenant_id " +
            "from platform_user order by created_at, id", connection);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            users.Add(new PlatformUser
            {
                Id = reader.GetString(0),
                Email = reader.GetString(1),
                PasswordHash = reader.GetString(2),
                Role = reader.GetString(3),
                IsDisabled = reader.GetBoolean(4),
                CreatedAt = PostgresDatabase.FromDb(reader.GetDateTime(5)),
                DefaultTenantId = reader.IsDBNull(6) ? null : reader.GetString(6)
            });
        }
        return users;
    }

    public void Save(PlatformUser user)
    {
        using var connection = _db.Open();
        using var command = new NpgsqlCommand(UpsertUser, connection);
        AddParameters(command, user);
        command.ExecuteNonQuery();
    }

    public void SaveAll(IReadOnlyList<PlatformUser> users)
    {
        if (users.Count == 0) return;
        using var connection = _db.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var user in users)
        {
            using var command = new NpgsqlCommand(UpsertUser, connection, transaction);
            AddParameters(command, user);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private static void AddParameters(NpgsqlCommand command, PlatformUser user)
    {
        command.Parameters.AddWithValue("@id", user.Id);
        command.Parameters.AddWithValue("@email", user.Email);
        command.Parameters.AddWithValue("@password_hash", user.PasswordHash);
        command.Parameters.AddWithValue("@role", user.Role);
        command.Parameters.AddWithValue("@is_disabled", user.IsDisabled);
        command.Parameters.AddWithValue("@created_at", PostgresDatabase.ToDb(user.CreatedAt));
        command.Parameters.AddWithValue("@default_tenant_id", (object?)user.DefaultTenantId ?? DBNull.Value);
    }
}
