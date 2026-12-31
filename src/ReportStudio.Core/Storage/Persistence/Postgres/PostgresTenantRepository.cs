using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>Tenants and memberships in PostgreSQL: one row per tenant, one row per membership.</summary>
public sealed class PostgresTenantRepository : ITenantRepository
{
    private const string UpsertTenant = """
        insert into tenant (id, name, key_hash, key_salt, key_prefix, created_at, disabled, job_retention, custom_roles, project_grants, notification_subscriptions, share_tokens)
        values (@id, @name, @key_hash, @key_salt, @key_prefix, @created_at, @disabled, @job_retention, @custom_roles, @project_grants, @notification_subscriptions, @share_tokens)
        on conflict (id) do update set
            name                     = excluded.name,
            key_hash                 = excluded.key_hash,
            key_salt                 = excluded.key_salt,
            key_prefix               = excluded.key_prefix,
            created_at               = excluded.created_at,
            disabled                 = excluded.disabled,
            job_retention            = excluded.job_retention,
            custom_roles             = excluded.custom_roles,
            project_grants           = excluded.project_grants,
            notification_subscriptions = excluded.notification_subscriptions,
            share_tokens             = excluded.share_tokens
        """;

    private readonly PostgresDatabase _db;

    public PostgresTenantRepository(PostgresDatabase db) => _db = db;

    public IReadOnlyList<Tenant> Load()
    {
        var tenants = new List<Tenant>();
        var byId = new Dictionary<string, Tenant>(StringComparer.OrdinalIgnoreCase);

        using var connection = _db.Open();
        using (var command = new NpgsqlCommand(
                   "select id, name, key_hash, key_salt, key_prefix, created_at, disabled, job_retention, custom_roles, project_grants, notification_subscriptions, share_tokens " +
                   "from tenant order by created_at, id", connection))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var tenant = new Tenant
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    KeyHash = reader.GetString(2),
                    KeySalt = reader.GetString(3),
                    KeyPrefix = reader.GetString(4),
                    CreatedAt = PostgresDatabase.FromDb(reader.GetDateTime(5)),
                    Disabled = reader.GetBoolean(6),
                    JobRetention = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    CustomRoles = reader.IsDBNull(8)
                        ? new List<TenantRoleDefinition>()
                        : JsonSerializer.Deserialize<List<TenantRoleDefinition>>(reader.GetString(8), Json.Options)
                          ?? new List<TenantRoleDefinition>(),
                    ProjectGrants = reader.IsDBNull(9)
                        ? new List<TenantProjectGrant>()
                        : JsonSerializer.Deserialize<List<TenantProjectGrant>>(reader.GetString(9), Json.Options)
                          ?? new List<TenantProjectGrant>(),
                    NotificationSubscriptions = reader.IsDBNull(10)
                        ? new List<ReportStudio.Notifications.NotificationSubscription>()
                        : JsonSerializer.Deserialize<List<ReportStudio.Notifications.NotificationSubscription>>(reader.GetString(10), Json.Options)
                          ?? new List<ReportStudio.Notifications.NotificationSubscription>(),
                    ShareTokens = reader.IsDBNull(11)
                        ? new List<ReportStudio.Tenancy.ShareToken>()
                        : JsonSerializer.Deserialize<List<ReportStudio.Tenancy.ShareToken>>(reader.GetString(11), Json.Options)
                          ?? new List<ReportStudio.Tenancy.ShareToken>()
                };
                tenants.Add(tenant);
                byId[tenant.Id] = tenant;
            }
        }

        using (var command = new NpgsqlCommand(
                   "select tenant_id, user_id, role, created_at from tenant_member order by tenant_id, user_id",
                   connection))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (!byId.TryGetValue(reader.GetString(0), out var tenant)) continue;
                tenant.Members.Add(new TenantMember
                {
                    UserId = reader.GetString(1),
                    Role = reader.GetString(2),
                    CreatedAt = PostgresDatabase.FromDb(reader.GetDateTime(3))
                });
            }
        }

        return tenants;
    }

    public void Save(Tenant tenant)
    {
        using var connection = _db.Open();
        using var transaction = connection.BeginTransaction();
        SaveCore(connection, transaction, tenant);
        transaction.Commit();
    }

    public void SaveAll(IReadOnlyList<Tenant> tenants)
    {
        if (tenants.Count == 0) return;
        using var connection = _db.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var tenant in tenants) SaveCore(connection, transaction, tenant);
        transaction.Commit();
    }

    private static void SaveCore(NpgsqlConnection connection, NpgsqlTransaction transaction, Tenant tenant)
    {
        using (var command = new NpgsqlCommand(UpsertTenant, connection, transaction))
        {
            command.Parameters.AddWithValue("@id", tenant.Id);
            command.Parameters.AddWithValue("@name", tenant.Name);
            command.Parameters.AddWithValue("@key_hash", tenant.KeyHash);
            command.Parameters.AddWithValue("@key_salt", tenant.KeySalt);
            command.Parameters.AddWithValue("@key_prefix", tenant.KeyPrefix);
            command.Parameters.AddWithValue("@created_at", PostgresDatabase.ToDb(tenant.CreatedAt));
            command.Parameters.AddWithValue("@disabled", tenant.Disabled);
            command.Parameters.AddWithValue("@job_retention", (object?)tenant.JobRetention ?? DBNull.Value);
            command.Parameters.Add(new NpgsqlParameter("@custom_roles", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(tenant.CustomRoles ?? new List<TenantRoleDefinition>(), Json.Options)
            });
            command.Parameters.Add(new NpgsqlParameter("@project_grants", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(tenant.ProjectGrants ?? new List<TenantProjectGrant>(), Json.Options)
            });
            command.Parameters.Add(new NpgsqlParameter("@notification_subscriptions", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(
                    tenant.NotificationSubscriptions ?? new List<ReportStudio.Notifications.NotificationSubscription>(),
                    Json.Options)
            });
            command.Parameters.Add(new NpgsqlParameter("@share_tokens", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(
                    tenant.ShareTokens ?? new List<ReportStudio.Tenancy.ShareToken>(), Json.Options)
            });
            command.ExecuteNonQuery();
        }

        // Memberships are a small set owned by the tenant: replace them as a unit so a
        // removed member cannot linger.
        using (var delete = new NpgsqlCommand("delete from tenant_member where tenant_id = @id", connection, transaction))
        {
            delete.Parameters.AddWithValue("@id", tenant.Id);
            delete.ExecuteNonQuery();
        }

        foreach (var member in tenant.Members)
        {
            using var insert = new NpgsqlCommand(
                "insert into tenant_member (tenant_id, user_id, role, created_at) values (@tenant, @user, @role, @created) " +
                "on conflict (tenant_id, user_id) do update set role = excluded.role",
                connection, transaction);
            insert.Parameters.AddWithValue("@tenant", tenant.Id);
            insert.Parameters.AddWithValue("@user", member.UserId);
            insert.Parameters.AddWithValue("@role", member.Role);
            insert.Parameters.AddWithValue("@created", PostgresDatabase.ToDb(member.CreatedAt));
            insert.ExecuteNonQuery();
        }
    }
}
