using Npgsql;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>One ordered, idempotent schema migration step.</summary>
public sealed record PostgresMigration(string Id, string Sql);

/// <summary>
/// PostgreSQL storage for tenant metadata, definition documents, render jobs and snapshots.
/// Schema changes are applied as an ordered list of versioned migrations recorded in
/// <c>schema_migration</c>; the whole run is guarded by an advisory lock so two instances
/// starting at once cannot race each other. Existing deployments that predate the migration
/// table are upgraded because the first migration is the idempotent baseline schema.
/// </summary>
public sealed class PostgresDatabase
{
    // Arbitrary constant: "REPORTSTUDIO" schema migration lock.
    private const long SchemaLockKey = 0x5253_0001;

    private static readonly PostgresMigration[] Migrations =
    {
        new("001_initial_schema", InitialSchema),
        new("002_governance", GovernanceSchema),
        new("003_project_grants", ProjectGrantsSchema),
        new("004_features", FeaturesSchema),
        new("005_notifications", NotificationsSchema),
        new("006_share_tokens", ShareTokensSchema),
        new("007_metric_snapshots", MetricSnapshotsSchema)
    };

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

    /// <summary>Ordered migration ids known to this build.</summary>
    public static IReadOnlyList<string> MigrationIds => Migrations.Select(m => m.Id).ToList();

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

    /// <summary>
    /// Applies every migration that is not yet recorded in <c>schema_migration</c>, in order,
    /// inside one transaction holding the schema advisory lock.
    /// </summary>
    public void EnsureSchema()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        using (var lockCommand = new NpgsqlCommand("select pg_advisory_xact_lock(@key)", connection, transaction))
        {
            lockCommand.Parameters.AddWithValue("@key", SchemaLockKey);
            lockCommand.ExecuteNonQuery();
        }

        using (var createMigrations = new NpgsqlCommand(
                   "create table if not exists schema_migration (" +
                   "id text primary key, applied_at timestamptz not null)", connection, transaction))
            createMigrations.ExecuteNonQuery();

        var applied = new HashSet<string>(StringComparer.Ordinal);
        using (var read = new NpgsqlCommand("select id from schema_migration", connection, transaction))
        using (var reader = read.ExecuteReader())
        {
            while (reader.Read()) applied.Add(reader.GetString(0));
        }

        foreach (var migration in Migrations)
        {
            if (applied.Contains(migration.Id)) continue;

            using (var command = new NpgsqlCommand(migration.Sql, connection, transaction))
                command.ExecuteNonQuery();

            using var record = new NpgsqlCommand(
                "insert into schema_migration (id, applied_at) values (@id, @applied_at)", connection, transaction);
            record.Parameters.AddWithValue("@id", migration.Id);
            record.Parameters.AddWithValue("@applied_at", ToDb(DateTime.Now));
            record.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Ids already recorded in <c>schema_migration</c>, in application order.</summary>
    public IReadOnlyList<string> AppliedMigrations()
    {
        var applied = new List<string>();
        using var connection = Open();
        using var command = new NpgsqlCommand("select id from schema_migration order by applied_at, id", connection);
        using var reader = command.ExecuteReader();
        while (reader.Read()) applied.Add(reader.GetString(0));
        return applied;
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

    private const string InitialSchema = """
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

        """;

    // Project-scoped metric snapshots (manual / scheduled), independent of report templates.
    // Kept in its own migration so existing databases that already applied 001 get the table too.
    private const string MetricSnapshotsSchema = """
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

    private const string GovernanceSchema = """
        -- Definition document schema version (sequential migrator).
        alter table definition add column if not exists schema_version integer not null default 1;

        -- Version history: one snapshot per saved definition version.
        create table if not exists definition_history (
            tenant_id text        not null,
            kind      text        not null,
            id        text        not null,
            version   integer     not null,
            saved_at  timestamptz not null,
            actor     text        null,
            action    text        not null,
            body      jsonb       not null,
            primary key (tenant_id, kind, id, version)
        );

        -- Audit log: who changed what, with a field-level diff (redacted, clipped).
        create table if not exists audit_log (
            tenant_id   text        not null,
            id          text        not null,
            at          timestamptz not null,
            actor       text        null,
            actor_role  text        null,
            action      text        not null,
            kind        text        null,
            entity_id   text        null,
            entity_name text        null,
            project     text        null,
            changes     jsonb       not null default '[]'::jsonb,
            primary key (tenant_id, id)
        );

        create index if not exists audit_log_at_idx
            on audit_log (tenant_id, at desc);
        """;

    private const string ProjectGrantsSchema = """
        -- Optional project / folder access restrictions per member.
        alter table tenant add column if not exists project_grants jsonb not null default '[]'::jsonb;
        """;

    private const string FeaturesSchema = """
        -- Runtime overrides for feature flags; definitions and lifecycle metadata live in code.
        create table if not exists feature_flag (
            key        text        primary key,
            enabled    boolean     not null,
            updated_at timestamptz not null,
            updated_by text
        );
        """;

    private const string NotificationsSchema = """
        -- Tenant notification subscriptions (email / WeCom / DingTalk / Feishu / webhook).
        alter table tenant add column if not exists notification_subscriptions jsonb not null default '[]'::jsonb;
        """;

    private const string ShareTokensSchema = """
        -- Dashboard share / embed tokens (hashed token values only).
        alter table tenant add column if not exists share_tokens jsonb not null default '[]'::jsonb;
        """;
}
