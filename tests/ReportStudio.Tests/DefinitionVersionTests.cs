using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Optimistic concurrency on the definition store: every save carries the version the client
/// loaded, a fresh save starts at 1, and a stale version raises a conflict instead of
/// overwriting the newer edit.
/// </summary>
public sealed class DefinitionVersionTests
{
    [Fact]
    public void NewDefinition_StartsAtVersionOne_AndIsPersisted()
    {
        using var env = new TestEnv();
        var saved = env.Store.Save(new MetricDefinition
        {
            Id = "m_versioned",
            Name = "带版本的度量值",
            Project = "版本项目",
            SourceId = TestEnv.SourceId,
            Agg = "count"
        });

        Assert.Equal(1, saved.Version);

        var reloaded = new ReportStore(env.Paths);
        var metric = reloaded.Metrics.Single(m => m.Id == "m_versioned");
        Assert.Equal(1, metric.Version);
        Assert.Equal("版本项目", metric.Project);
        Assert.Contains("版本项目", reloaded.ProjectNames());
    }

    [Fact]
    public void Update_BumpsVersion_AndKeepsOneRow()
    {
        using var env = new TestEnv();
        var metric = env.Store.Save(new MetricDefinition
        {
            Id = "m_bump", Name = "第一版", SourceId = TestEnv.SourceId, Agg = "count"
        });
        Assert.Equal(1, metric.Version);

        metric.Name = "第二版";
        var updated = env.Store.Save(metric);

        Assert.Equal(2, updated.Version);
        Assert.Single(env.Store.Metrics, m => m.Id == "m_bump");
        Assert.Equal("第二版", new ReportStore(env.Paths).Metrics.Single(m => m.Id == "m_bump").Name);
    }

    [Fact]
    public void StaleVersion_IsRejectedInsteadOfOverwriting()
    {
        using var env = new TestEnv();
        var metric = env.Store.Save(new MetricDefinition
        {
            Id = "m_clash", Name = "初版", SourceId = TestEnv.SourceId, Agg = "count"
        });

        metric.Name = "别人改的";
        env.Store.Save(metric); // version 2

        // A second editor still holds version 1.
        var stale = new MetricDefinition
        {
            Id = "m_clash", Name = "我改的", SourceId = TestEnv.SourceId, Agg = "count", Version = 1
        };
        var conflict = Assert.Throws<DefinitionConflictException>(() => env.Store.Save(stale));
        Assert.Equal(2, conflict.CurrentVersion);
        Assert.Equal("m_clash", conflict.Id);

        // The newer edit survives.
        Assert.Equal("别人改的", env.Store.Metrics.Single(m => m.Id == "m_clash").Name);
        Assert.Equal("别人改的", new ReportStore(env.Paths).Metrics.Single(m => m.Id == "m_clash").Name);
    }

    [Fact]
    public void ClientWithoutVersion_KeepsLastWriteWins()
    {
        using var env = new TestEnv();
        var first = env.Store.Save(new TableDefinition
        {
            Id = "tbl_nover", Name = "一", SourceId = TestEnv.SourceId,
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        });
        Assert.Equal(1, first.Version);

        // Older frontends do not echo the version back (0 = unchecked).
        var second = new TableDefinition
        {
            Id = "tbl_nover", Name = "二", SourceId = TestEnv.SourceId,
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        };
        var saved = env.Store.Save(second);

        Assert.Equal(2, saved.Version);
        Assert.Equal("二", env.Store.Tables.Single(t => t.Id == "tbl_nover").Name);
    }

    [Fact]
    public void Delete_RemovesFromStoreAndRepository()
    {
        using var env = new TestEnv();
        env.Store.Save(new DashboardDefinition { Id = "db_delete", Name = "待删看板" });

        Assert.True(env.Store.DeleteDashboard("db_delete"));
        Assert.DoesNotContain(env.Store.Dashboards, d => d.Id == "db_delete");
        Assert.DoesNotContain(new ReportStore(env.Paths).Dashboards, d => d.Id == "db_delete");
        Assert.False(env.Store.DeleteDashboard("db_delete"));
    }

    [Fact]
    public void Reload_PicksUpWritesMadeThroughAnotherRepository()
    {
        using var env = new TestEnv();
        env.Store.Save(new DataSourceDefinition
        {
            Id = "ds_shared", Name = "共享数据源", FilePath = "samples/测试明细.xlsx", Sheet = "明细"
        });

        // Simulate a second instance writing the same tenant directory.
        var other = new ReportStore(env.Paths);
        var dataSource = other.DataSources.Single(d => d.Id == "ds_shared");
        dataSource.Name = "另一实例改名";
        other.Save(dataSource);

        Assert.Equal("共享数据源", env.Store.DataSources.Single(d => d.Id == "ds_shared").Name);
        env.Store.Reload();
        Assert.Equal("另一实例改名", env.Store.DataSources.Single(d => d.Id == "ds_shared").Name);
    }

    [Fact]
    public void JsonFile_CarriesVersionAndTimestamps()
    {
        using var env = new TestEnv();
        env.Store.Save(new MetricDefinition
        {
            Id = "m_shape", Name = "形状", SourceId = TestEnv.SourceId, Agg = "count"
        });

        var text = File.ReadAllText(Path.Combine(env.Paths.DataDir, "metrics.json"));
        Assert.Contains("\"version\": 1", text);
        Assert.Contains("updatedAt", text);
        Assert.Contains("m_shape", text);
    }
}
