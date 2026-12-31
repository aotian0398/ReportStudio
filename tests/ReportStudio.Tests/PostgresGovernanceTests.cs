using Npgsql;
using ReportStudio.Models;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Storage.Persistence.Postgres;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// PostgreSQL schema migrations, definition history and audit log. Gated on <c>RS_TEST_PG</c>
/// like the other PostgreSQL tests; each test uses its own throw-away tenant id.
/// </summary>
public sealed class PostgresGovernanceTests : IDisposable
{
    private static readonly string? Connection = Environment.GetEnvironmentVariable("RS_TEST_PG");

    private readonly PostgresDatabase? _db;
    private readonly string _tenantId = "t_test_" + Guid.NewGuid().ToString("N")[..10];
    private readonly string? _root;

    public PostgresGovernanceTests()
    {
        if (string.IsNullOrWhiteSpace(Connection)) return;
        _db = new PostgresDatabase(Connection!);
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "pg-gov-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Migrations_AreRecordedInOrder_AndRerunningIsIdempotent()
    {
        if (_db is null) return;
        var applied = _db.AppliedMigrations();
        Assert.Equal(PostgresDatabase.MigrationIds, applied.Where(PostgresDatabase.MigrationIds.Contains).ToList());

        _db.EnsureSchema();
        var again = _db.AppliedMigrations();
        Assert.Equal(PostgresDatabase.MigrationIds.Count, again.Count(id => PostgresDatabase.MigrationIds.Contains(id)));
    }

    [Fact]
    public void HistoryAndAudit_RoundTripThroughPostgres()
    {
        if (_db is null) return;
        var store = NewStore(_tenantId);

        MetricDefinition metric;
        using (ChangeContext.Begin("alice@example.com", "Member"))
        {
            metric = store.Save(new MetricDefinition
            {
                Id = "m_pg_gov",
                Name = "PG 治理",
                Project = "治理项目",
                SourceId = "ds_x",
                Agg = "count",
                Format = "#,##0"
            });
        }
        using (ChangeContext.Begin("bob@example.com", "Owner"))
        {
            metric.Name = "PG 治理二版";
            metric.Format = "0.0%";
            store.Save(metric);
        }

        var reloaded = NewStore(_tenantId);
        var single = reloaded.Metrics.Single(m => m.Id == "m_pg_gov");
        Assert.Equal(DefinitionSchema.CurrentVersion, single.SchemaVersion);
        Assert.Equal(2, single.Version);

        var history = reloaded.History(DefinitionKind.Metric, "m_pg_gov");
        Assert.Equal(2, history.Count);
        Assert.Equal(2, history[0].Version);
        Assert.Equal("update", history[0].Action);
        Assert.Equal("bob@example.com", history[0].Actor);

        var audit = reloaded.AuditLog(10);
        Assert.Equal(2, audit.Count);
        Assert.Equal("update", audit[0].Action);
        Assert.Equal("Owner", audit[0].ActorRole);
        Assert.Contains(audit[0].Changes, c => c.Path == "name" && c.Before == "PG 治理" && c.After == "PG 治理二版");

        using (ChangeContext.Begin("carol@example.com", "Owner"))
        {
            var rolled = reloaded.Rollback(DefinitionKind.Metric, "m_pg_gov", 1);
            var restored = Assert.IsType<MetricDefinition>(rolled);
            Assert.Equal("PG 治理", restored.Name);
            Assert.Equal(3, restored.Version);
        }

        Assert.Equal("PG 治理", NewStore(_tenantId).Metrics.Single(m => m.Id == "m_pg_gov").Name);
        Assert.Equal(3, NewStore(_tenantId).History(DefinitionKind.Metric, "m_pg_gov").Count);
        Assert.Equal("rollback", NewStore(_tenantId).AuditLog(10)[0].Action);
    }

    [Fact]
    public void FeatureFlagOverrides_RoundTripThroughPostgres()
    {
        if (_db is null) return;
        try
        {
            var service = new ReportStudio.Features.FeatureFlagService(
                new PostgresFeatureFlagRepository(_db));
            var saved = service.SetEnabled("notify.webhooks", true, "pg-tester@example.com");
            Assert.NotNull(saved);
            Assert.True(saved!.Enabled);
            Assert.Equal("pg-tester@example.com", saved.UpdatedBy);

            var reloaded = new ReportStudio.Features.FeatureFlagService(
                new PostgresFeatureFlagRepository(_db));
            Assert.True(reloaded.IsEnabled("notify.webhooks"));
            var state = reloaded.Get("notify.webhooks");
            Assert.NotNull(state);
            Assert.Equal("pg-tester@example.com", state!.UpdatedBy);
            Assert.NotNull(state.UpdatedAt);
        }
        finally
        {
            using var connection = _db.Open();
            using var command = new NpgsqlCommand("delete from feature_flag where key = 'notify.webhooks'", connection);
            command.ExecuteNonQuery();
        }
    }

    private ReportStore NewStore(string tenantId) =>
        new(new AppPaths(Path.Combine(_root!, tenantId, "data")), new PostgresDefinitionRepository(_db!, tenantId));

    public void Dispose()
    {
        if (_db is not null)
        {
            try
            {
                using var connection = _db.Open();
                foreach (var table in new[] { "definition", "definition_history", "audit_log" })
                {
                    using var command = new NpgsqlCommand($"delete from {table} where tenant_id = @tenant", connection);
                    command.Parameters.AddWithValue("@tenant", _tenantId);
                    command.ExecuteNonQuery();
                }
            }
            catch
            {
                // best effort; ids are unique per run
            }
        }
        if (_root is not null)
        {
            try { Directory.Delete(_root, true); } catch { /* temp files may still be mapped */ }
        }
    }
}
