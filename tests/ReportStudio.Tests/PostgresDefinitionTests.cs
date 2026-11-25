using Npgsql;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Storage.Persistence.Postgres;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// PostgreSQL definition storage (datasources / metrics / tables / templates / dashboards).
/// Gated on <c>RS_TEST_PG</c> exactly like <see cref="PostgresRepositoryTests"/>; each test
/// works inside its own throw-away tenant id and removes its rows afterwards.
/// </summary>
public sealed class PostgresDefinitionTests : IDisposable
{
    private static readonly string? Connection = Environment.GetEnvironmentVariable("RS_TEST_PG");

    private readonly PostgresDatabase? _db;
    private readonly string _tenantId = "t_test_" + Guid.NewGuid().ToString("N")[..10];
    private readonly string? _root;

    public PostgresDefinitionTests()
    {
        if (string.IsNullOrWhiteSpace(Connection)) return;
        _db = new PostgresDatabase(Connection!);
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "pg-defs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void DefinitionsRoundTripThroughPostgres()
    {
        if (_db is null) return;
        var store = NewStore(_tenantId);
        store.Save(new MetricDefinition
        {
            Id = "m_pg",
            Name = "PG 度量值",
            Project = "项目甲",
            SourceId = "ds_x",
            Agg = "count",
            Format = "#,##0"
        });

        var reloaded = NewStore(_tenantId);
        var metric = reloaded.Metrics.Single(m => m.Id == "m_pg");
        Assert.Equal("项目甲", metric.Project);
        Assert.Equal("ds_x", metric.SourceId);
        Assert.Equal("#,##0", metric.Format);
        Assert.Equal(1, metric.Version);
        Assert.Contains("项目甲", reloaded.ProjectNames());
    }

    [Fact]
    public void StoreSavesAndDetectsConflicts()
    {
        if (_db is null) return;
        var store = NewStore(_tenantId);

        var table = store.Save(new TableDefinition
        {
            Id = "tbl_pg",
            Name = "第一版",
            SourceId = "ds_x",
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        });
        Assert.Equal(1, table.Version);

        table.Name = "第二版";
        Assert.Equal(2, store.Save(table).Version);

        var stale = new TableDefinition
        {
            Id = "tbl_pg",
            Name = "我改的",
            SourceId = "ds_x",
            Version = 1,
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        };
        var conflict = Assert.Throws<DefinitionConflictException>(() => store.Save(stale));
        Assert.Equal(2, conflict.CurrentVersion);
        Assert.Equal("第二版", NewStore(_tenantId).Tables.Single(t => t.Id == "tbl_pg").Name);
    }

    [Fact]
    public void DefinitionsAreTenantScoped()
    {
        if (_db is null) return;
        var otherTenant = "t_test_" + Guid.NewGuid().ToString("N")[..10];
        try
        {
            NewStore(_tenantId).Save(new DataSourceDefinition
            {
                Id = "ds_same",
                Name = "同名数据源",
                FilePath = "samples/a.xlsx",
                Sheet = "明细"
            });

            Assert.Single(NewStore(_tenantId).DataSources);
            Assert.Empty(NewStore(otherTenant).DataSources);
        }
        finally
        {
            DeleteTenantRows(otherTenant);
        }
    }

    [Fact]
    public void DeleteRemovesTheDefinition()
    {
        if (_db is null) return;
        var store = NewStore(_tenantId);
        store.Save(new DashboardDefinition { Id = "db_pg", Name = "看板" });

        Assert.True(store.DeleteDashboard("db_pg"));
        Assert.Empty(NewStore(_tenantId).Dashboards);
        Assert.False(store.DeleteDashboard("db_pg"));
    }

    [Fact]
    public void StoreReloadPicksUpAnotherInstancesWrite()
    {
        if (_db is null) return;
        var first = NewStore(_tenantId);
        var second = NewStore(_tenantId);

        first.Save(new MetricDefinition { Id = "m_cross", Name = "跨实例", SourceId = "ds_x", Agg = "count" });

        Assert.DoesNotContain(second.Metrics, m => m.Id == "m_cross");
        second.Reload();
        Assert.Equal("跨实例", second.Metrics.Single(m => m.Id == "m_cross").Name);
    }

    private ReportStore NewStore(string tenantId) =>
        new(new AppPaths(Path.Combine(_root!, tenantId, "data")), new PostgresDefinitionRepository(_db!, tenantId));

    private void DeleteTenantRows(string tenantId)
    {
        using var connection = _db!.Open();
        using var command = new NpgsqlCommand("delete from definition where tenant_id = @tenant", connection);
        command.Parameters.AddWithValue("@tenant", tenantId);
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        if (_db is not null)
        {
            try { DeleteTenantRows(_tenantId); } catch { /* best effort, ids are unique per run */ }
        }
        if (_root is not null)
        {
            try { Directory.Delete(_root, true); } catch { /* temp files may still be mapped */ }
        }
    }
}
