using Npgsql;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>
/// PostgreSQL storage for tenant metadata (stage 1 of the storage migration: tenants,
/// memberships and platform accounts). Schema creation is idempotent and guarded by an
/// advisory lock so two instances starting at once cannot race each other.
/// <para>
/// Later stages add the definition documents, render jobs and snapshots; blobs
/// (templates / uploads / reports) stay on disk until the blob-storage stage.
/// </para>
/// </summary>
public sealed class PostgresDatabase
{
    // Arbitrary constant: "REPORTSTUDIO" schema migration lock.
    private const long SchemaLockKey = 0x5253_0001;

    public PostgresDatabase(string connectionString, bool autoMigrate = true, int commandTimeoutSeconds = 0)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("PostgreSQL 连接字符串不能为空（Storage:Postgres:ConnectionString）。", nameof(connectionString));

        var builder = new NpgsqlConnectionStringBuilder(connectionString.Trim());
        if (commandTimeoutSeconds > 0) builder.CommandTimeout = commandTimeoutSeconds;
        CommandTimeoutSeconds = builder.CommandTimeout;
        ConnectionString = builder.ConnectionString;
        if (autoMigrate) EnsureSchema();
    }

    public string ConnectionString { get; }

    /// <summary>Default command timeout (seconds) applied to commands created from this storage.</summary>
    public int CommandTimeoutSeconds { get; }

    public NpgsqlConnection Open()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        return connection;
    }

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Creates the database named in the connection string when it does not exist yet.</summary>
    public bool EnsureDatabase()
    {
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString);
        var database = builder.Database;
        if (string.IsNullOrWhiteSpace(database))
            throw new InvalidOperationException("连接字符串缺少 Database。");

        builder.Database = "postgres";
        using var connection = new NpgsqlConnection(builder.ConnectionString);
        connection.Open();

        using (var exists = new NpgsqlCommand("select 1 from pg_database where datname = @name", connection))
        {
            exists.Parameters.AddWithValue("@name", database);
            if (exists.ExecuteScalar() is not null) return false;
        }

        using var create = new NpgsqlCommand($"create database {Quote(database)}", connection);
        create.ExecuteNonQuery();
        return true;
    }

    public void EnsureSchema()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        using (var lockCommand = new NpgsqlCommand("select pg_advisory_xact_lock(@key)", connection, transaction))
        {
            lockCommand.Parameters.AddWithValue("@key", SchemaLockKey);
            lockCommand.ExecuteNonQuery();
        }

        using (var command = new NpgsqlCommand(Schema, connection, transaction))
            command.ExecuteNonQuery();

        transaction.Commit();
    }

    /// <summary>Row counts per storage table, used by the migration tool and /api/health.</summary>
    public IReadOnlyDictionary<string, long> Counts()
    {
        var counts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var connection = Open();
        foreach (var table in new[] { "tenant", "tenant_member", "platform_user", "definition", "render_job", "snapshot", "metric_snapshot" })
        {
            using var command = new NpgsqlCommand($"select count(*) from {table}", connection);
            counts[table] = Convert.ToInt64(command.ExecuteScalar());
        }
        return counts;
    }

    /// <summary>The model stores local wall-clock times; PostgreSQL timestamptz stores instants.</summary>
    internal static DateTime ToDb(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime()
    };

    internal static DateTime FromDb(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToLocalTime();

    private static string Quote(string identifier) => '"' + identifier.Replace("\"", "\"\"") + '"';

    private const string Schema = """
        create table if not exists tenant (
            id            text        primary key,
            name          text        not null,
            key_hash      text        not null,
            key_salt      text        not null,
            key_prefix    text        not null,
            created_at    timestamptz not null,
            disabled      boolean     not null default false,
            job_retention integer     null,
            custom_roles  jsonb       not null default '[]'::jsonb
        );

        -- Existing deployments predate tenant-defined row-security roles.
        alter table tenant add column if not exists custom_roles jsonb not null default '[]'::jsonb;

        create table if not exists tenant_member (
            tenant_id  text        not null references tenant (id) on delete cascade,
            user_id    text        not null,
            role       text        not null,
            created_at timestamptz not null,
            primary key (tenant_id, user_id)
        );

        create table if not exists platform_user (
            id                text        primary key,
            email             text        not null,
            password_hash     text        not null,
            role              text        not null,
            is_disabled       boolean     not null default false,
            created_at        timestamptz not null,
            default_tenant_id text        null
        );

        create unique index if not exists platform_user_email_key
            on platform_user (lower(email));

        -- Per-account AI assistant conversation (one current conversation per tenant + user).
        create table if not exists agent_conversation (
            tenant_id  text        not null,
            user_id    text        not null,
            session_id text        not null,
            updated_at timestamptz not null,
            body       jsonb       not null,
            primary key (tenant_id, user_id)
        );

        -- Workspace-configured AI skills (business terminology injected into the assistant prompt).
        create table if not exists agent_skill (
            tenant_id  text        not null,
            id         text        not null,
            name       text        not null,
            project    text        not null default '',
            enabled    boolean     not null default true,
            updated_at timestamptz not null,
            body       jsonb       not null,
            primary key (tenant_id, id)
        );

        create table if not exists definition (
            tenant_id  text        not null,
            kind       text        not null,
            id         text        not null,
            name       text        not null,
            project    text        not null,
            version    integer     not null default 1,
            updated_at timestamptz not null,
            body       jsonb       not null,
            primary key (tenant_id, kind, id)
        );

        create index if not exists definition_project_idx
            on definition (tenant_id, kind, project);

        create table if not exists render_job (
            tenant_id   text        not null,
            id          text        not null,
            template_id text        not null,
            status      text        not null,
            created_at  timestamptz not null,
            updated_at  timestamptz not null,
            started_at  timestamptz null,
            finished_at timestamptz null,
            claimed_by  text        null,
            body        jsonb       not null,
            primary key (tenant_id, id)
        );

        -- Existing deployments predate claimed_by.
        alter table render_job add column if not exists claimed_by text;

        create index if not exists render_job_queue_idx
            on render_job (status, created_at);
        create index if not exists render_job_tenant_idx
            on render_job (tenant_id, created_at desc);

        create table if not exists snapshot (
            tenant_id     text        not null,
            id            text        not null,
            template_id   text        not null,
            template_name text        not null,
            job_id        text        null,
            period_key    text        not null,
            period_start  date        null,
            period_end    date        null,
            granularity   text        not null,
            created_at    timestamptz not null,
            row_security_role text    null,
            payload       bytea       not null,
            primary key (tenant_id, id)
        );

        -- Existing deployments predate role-scoped snapshots.
        alter table snapshot add column if not exists row_security_role text;

        create index if not exists snapshot_template_idx
            on snapshot (tenant_id, template_id, created_at desc);

        -- Project-scoped metric snapshots (manual / scheduled), independent of report templates.
        create table if not exists metric_snapshot (
            tenant_id         text        not null,
            id                text        not null,
            project           text        not null,
            name              text        not null,
            note              text        null,
            as_of             date        not null,
            created_at        timestamptz not null,
            source            text        not null,
            schedule_id       text        null,
            schedule_name     text        null,
            row_security_role text        null,
            metric_ids        text[]      not null default '{}',
            metric_count      integer     not null default 0,
            error_count       integer     not null default 0,
            payload           bytea       not null,
            primary key (tenant_id, id)
        );

        create index if not exists metric_snapshot_project_idx
            on metric_snapshot (tenant_id, project, as_of desc, created_at desc);
        """;
}
