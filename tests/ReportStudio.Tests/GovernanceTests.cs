using System.Text.Json.Nodes;
using ReportStudio.Models;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Definition schema versioning / migration, version history and the audit log (with field-level
/// diff and rollback going through the normal version + audit path).
/// </summary>
public sealed class GovernanceTests
{
    private static MetricDefinition NewMetric(string id = "m_gov", string name = "治理度量", string format = "#,##0") =>
        new()
        {
            Id = id,
            Name = name,
            Project = "治理项目",
            SourceId = TestEnv.SourceId,
            Agg = "count",
            Format = format
        };

    [Fact]
    public void NewDefinition_CarriesCurrentSchemaVersion()
    {
        using var env = new TestEnv();
        var saved = env.Store.Save(NewMetric("m_schema"));

        Assert.Equal(DefinitionSchema.CurrentVersion, saved.SchemaVersion);
        var text = File.ReadAllText(Path.Combine(env.Paths.DataDir, "metrics.json"));
        Assert.Contains("\"schemaVersion\": 1", text);

        var reloaded = new ReportStore(env.Paths).Metrics.Single(m => m.Id == "m_schema");
        Assert.Equal(DefinitionSchema.CurrentVersion, reloaded.SchemaVersion);
    }

    [Fact]
    public void LegacyDocumentWithoutSchemaVersion_IsTreatedAsVersionOne()
    {
        using var env = new TestEnv();
        Directory.CreateDirectory(env.Paths.DataDir);
        File.WriteAllText(Path.Combine(env.Paths.DataDir, "metrics.json"), """
            [
              {
                "id": "m_legacy",
                "name": "旧版度量",
                "project": "治理项目",
                "sourceId": "ds_test",
                "agg": "count",
                "format": "#,##0",
                "version": 3,
                "updatedAt": "2026-01-02T03:04:05"
              }
            ]
            """);

        var store = new ReportStore(env.Paths);
        var metric = store.Metrics.Single(m => m.Id == "m_legacy");
        Assert.Equal(DefinitionSchema.InitialVersion, metric.SchemaVersion);
        Assert.Equal(3, metric.Version);
    }

    [Fact]
    public void MigrationChain_UpgradesInOrder_AndPersistsTheResult()
    {
        using var env = new TestEnv();
        Directory.CreateDirectory(env.Paths.DataDir);
        File.WriteAllText(Path.Combine(env.Paths.DataDir, "metrics.json"), """
            [
              {
                "id": "m_chain",
                "name": "链式迁移",
                "project": "治理项目",
                "sourceId": "ds_test",
                "agg": "count",
                "format": "#,##0",
                "version": 2,
                "updatedAt": "2026-01-02T03:04:05"
              }
            ]
            """);

        var migrator = new DefinitionMigrator(3, new[]
        {
            new DefinitionMigration(1, 2, null, body =>
            {
                body["format"] = "#,##0.0";
                return body;
            }),
            new DefinitionMigration(2, 3, null, body =>
            {
                body["format"] = "#,##0.00";
                return body;
            })
        });

        var store = new ReportStore(env.Paths, new JsonDefinitionRepository(env.Paths.DataDir), migrator);
        var metric = store.Metrics.Single(m => m.Id == "m_chain");
        Assert.Equal(3, metric.SchemaVersion);
        Assert.Equal("#,##0.00", metric.Format);
        Assert.Equal(2, metric.Version); // optimistic version is not touched by schema migration

        // The upgraded document was written back so the next start does not migrate again.
        var raw = JsonNode.Parse(File.ReadAllText(Path.Combine(env.Paths.DataDir, "metrics.json")))!.AsArray()[0]!.AsObject();
        Assert.Equal(3, raw["schemaVersion"]!.GetValue<int>());
        Assert.Equal("#,##0.00", raw["format"]!.GetValue<string>());
    }

    [Fact]
    public void MissingMigrationStep_LeavesDocumentAtTheLastReachedVersion()
    {
        using var env = new TestEnv();
        Directory.CreateDirectory(env.Paths.DataDir);
        File.WriteAllText(Path.Combine(env.Paths.DataDir, "metrics.json"), """
            [
              {
                "id": "m_gap",
                "name": "缺口迁移",
                "project": "治理项目",
                "sourceId": "ds_test",
                "agg": "count",
                "format": "#,##0",
                "version": 1,
                "schemaVersion": 1,
                "updatedAt": "2026-01-02T03:04:05"
              }
            ]
            """);

        // Target is 3 but only the 1 -> 2 step exists.
        var migrator = new DefinitionMigrator(3, new[]
        {
            new DefinitionMigration(1, 2, null, body =>
            {
                body["format"] = "#,##0.000";
                return body;
            })
        });

        var store = new ReportStore(env.Paths, new JsonDefinitionRepository(env.Paths.DataDir), migrator);
        var metric = store.Metrics.Single(m => m.Id == "m_gap");
        Assert.Equal(2, metric.SchemaVersion);
        Assert.Equal("#,##0.000", metric.Format);

        var again = new ReportStore(env.Paths, new JsonDefinitionRepository(env.Paths.DataDir), migrator);
        Assert.Equal(2, again.Metrics.Single(m => m.Id == "m_gap").SchemaVersion);
    }

    [Fact]
    public void MigrationForAnotherKind_DoesNotApply()
    {
        var metricDoc = new DefinitionDocument(
            DefinitionKind.Metric, "m_a", "甲", "p", 1, DefinitionSchema.InitialVersion, DateTime.Now,
            new JsonObject { ["id"] = "m_a", ["name"] = "甲", ["format"] = "#,##0" });
        var migrator = new DefinitionMigrator(2, new[]
        {
            new DefinitionMigration(1, 2, DefinitionKind.Dashboard, body => body)
        });

        Assert.False(migrator.TryMigrate(metricDoc, out _));
    }

    [Fact]
    public void Migrator_RejectsBackwardsOrDuplicateSteps()
    {
        Assert.Throws<ArgumentException>(() => new DefinitionMigrator(2, new[]
        {
            new DefinitionMigration(2, 1, null, body => body)
        }));
        Assert.Throws<ArgumentException>(() => new DefinitionMigrator(3, new[]
        {
            new DefinitionMigration(1, 2, null, body => body),
            new DefinitionMigration(1, 3, null, body => body)
        }));
    }

    [Fact]
    public void Save_WritesHistoryAndAudit_WithFieldLevelDiffAndActor()
    {
        using var env = new TestEnv();
        MetricDefinition created;
        using (ChangeContext.Begin("alice@example.com", "Member"))
            created = env.Store.Save(NewMetric("m_audit", "初审", "#,##0"));

        var history = env.Store.History(DefinitionKind.Metric, "m_audit");
        Assert.Single(history);
        Assert.Equal(1, history[0].Version);
        Assert.Equal("create", history[0].Action);
        Assert.Equal("alice@example.com", history[0].Actor);

        using (ChangeContext.Begin("bob@example.com", "Owner"))
        {
            created.Name = "复审";
            created.Format = "0.00%";
            env.Store.Save(created);
        }

        history = env.Store.History(DefinitionKind.Metric, "m_audit");
        Assert.Equal(2, history.Count);
        Assert.Equal(2, history[0].Version);
        Assert.Equal("update", history[0].Action);
        Assert.Equal("bob@example.com", history[0].Actor);

        var audit = env.Store.AuditLog(10);
        Assert.Equal(2, audit.Count);
        Assert.Equal("update", audit[0].Action);
        Assert.Equal("bob@example.com", audit[0].Actor);
        Assert.Equal("Owner", audit[0].ActorRole);
        Assert.Equal(DefinitionKind.Metric, audit[0].Kind);
        Assert.Equal("m_audit", audit[0].EntityId);
        Assert.Contains(audit[0].Changes, c => c.Path == "name" && c.Before == "初审" && c.After == "复审");
        Assert.Contains(audit[0].Changes, c => c.Path == "format" && c.Before == "#,##0" && c.After == "0.00%");
        Assert.DoesNotContain(audit[0].Changes, c => c.Path == "version");
        Assert.DoesNotContain(audit[0].Changes, c => c.Path == "updatedAt");

        var first = audit[1];
        Assert.Equal("create", first.Action);
        Assert.Equal("alice@example.com", first.Actor);
        Assert.Contains(first.Changes, c => c.Path == "name" && c.Before is null && c.After == "初审");

        // Persisted across a reload.
        var reloaded = new ReportStore(env.Paths);
        Assert.Equal(2, reloaded.History(DefinitionKind.Metric, "m_audit").Count);
        Assert.Equal(2, reloaded.AuditLog(10).Count);
    }

    [Fact]
    public void AuditDiff_RedactsSecrets()
    {
        using var env = new TestEnv();
        using (ChangeContext.Begin("alice@example.com", "Owner"))
        {
            var source = new DataSourceDefinition
            {
                Id = "ds_secret",
                Name = "密钥数据源",
                FilePath = "samples/a.xlsx",
                Sheet = "明细",
                ConnectionString = "Host=db;Password=super-secret-1"
            };
            env.Store.Save(source);
            source.ConnectionString = "Host=db;Password=super-secret-2";
            env.Store.Save(source);
        }

        var audit = env.Store.AuditLog(10);
        Assert.Equal(2, audit.Count);
        var serialized = System.Text.Json.JsonSerializer.Serialize(audit);
        Assert.DoesNotContain("super-secret", serialized);
        Assert.Contains(audit[1].Changes, c => c.Path == "connectionString" && c.Before is null && c.After == "***");
        // Changing only a secret value is still recorded as a redacted change on its own path.
        Assert.Contains(audit[0].Changes, c => c.Path == "connectionString" && c.Before == "***" && c.After == "***");
    }

    [Fact]
    public void Rollback_CreatesANewVersionAndRecordsAudit()
    {
        using var env = new TestEnv();
        var metric = env.Store.Save(NewMetric("m_rb", "第一版", "#,##0"));
        Assert.Equal(1, metric.Version);

        metric.Name = "第二版";
        metric.Format = "0.00%";
        env.Store.Save(metric);
        Assert.Equal(2, metric.Version);

        object? restored;
        using (ChangeContext.Begin("carol@example.com", "Owner"))
            restored = env.Store.Rollback(DefinitionKind.Metric, "m_rb", 1);

        var rolled = Assert.IsType<MetricDefinition>(restored);
        Assert.Equal("第一版", rolled.Name);
        Assert.Equal("#,##0", rolled.Format);
        Assert.Equal(3, rolled.Version);
        Assert.Equal("第一版", env.Store.Metrics.Single(m => m.Id == "m_rb").Name);

        var history = env.Store.History(DefinitionKind.Metric, "m_rb");
        Assert.Equal(3, history.Count);
        Assert.Equal(3, history[0].Version);
        Assert.Equal("rollback", history[0].Action);
        Assert.Equal("carol@example.com", history[0].Actor);

        var latest = env.Store.AuditLog(10)[0];
        Assert.Equal("rollback", latest.Action);
        Assert.Contains(latest.Changes, c => c.Path == "name" && c.Before == "第二版" && c.After == "第一版");

        // Persisted and reloadable.
        var reloaded = new ReportStore(env.Paths).Metrics.Single(m => m.Id == "m_rb");
        Assert.Equal("第一版", reloaded.Name);
        Assert.Equal(3, reloaded.Version);
    }

    [Fact]
    public void Rollback_UnknownVersion_ReturnsNull()
    {
        using var env = new TestEnv();
        env.Store.Save(NewMetric("m_rb_missing"));
        Assert.Null(env.Store.Rollback(DefinitionKind.Metric, "m_rb_missing", 99));
        Assert.Null(env.Store.Rollback(DefinitionKind.Metric, "does_not_exist", 1));
    }

    [Fact]
    public void Delete_WritesAuditButKeepsHistorySnapshots()
    {
        using var env = new TestEnv();
        using (ChangeContext.Begin("alice@example.com", "Owner"))
        {
            env.Store.Save(NewMetric("m_del"));
            Assert.True(env.Store.DeleteMetric("m_del"));
        }

        Assert.Single(env.Store.History(DefinitionKind.Metric, "m_del"));
        var latest = env.Store.AuditLog(10)[0];
        Assert.Equal("delete", latest.Action);
        Assert.Equal("m_del", latest.EntityId);
        Assert.Contains(latest.Changes, c => c.Path == "name" && c.Before == "治理度量" && c.After is null);
    }

    [Fact]
    public void RecordAudit_AppendsNonDefinitionEntries()
    {
        using var env = new TestEnv();
        using (ChangeContext.Begin("owner@example.com", "Owner"))
        {
            env.Store.RecordAudit("member.add", "u_1", "u1@example.com", "tenant_x",
                changes: new[] { new AuditChange("role", null, "Member") });
        }

        var latest = env.Store.AuditLog(10)[0];
        Assert.Equal("member.add", latest.Action);
        Assert.Null(latest.Kind);
        Assert.Equal("u_1", latest.EntityId);
        Assert.Equal("owner@example.com", latest.Actor);
        Assert.Single(latest.Changes);
    }
}
