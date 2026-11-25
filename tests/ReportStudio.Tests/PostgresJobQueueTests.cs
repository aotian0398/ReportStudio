using Npgsql;
using ReportStudio.Models;
using ReportStudio.Storage.Persistence;
using ReportStudio.Storage.Persistence.Postgres;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// PostgreSQL render jobs, the shared queue (FOR UPDATE SKIP LOCKED) and snapshots.
/// Gated on <c>RS_TEST_PG</c> like the other PostgreSQL tests.
/// </summary>
public sealed class PostgresJobQueueTests : IDisposable
{
    private static readonly string? Connection = Environment.GetEnvironmentVariable("RS_TEST_PG");

    private readonly PostgresDatabase? _db;
    private readonly string _tenantId = "t_test_" + Guid.NewGuid().ToString("N")[..10];

    public PostgresJobQueueTests()
    {
        if (string.IsNullOrWhiteSpace(Connection)) return;
        _db = new PostgresDatabase(Connection!);
        DeleteTenantRows();
    }

    [Fact]
    public void JobRoundTripsThroughPostgres()
    {
        if (_db is null) return;
        var store = new JobStore(new PostgresJobRepository(_db, _tenantId));
        var job = NewJob();
        job.Period = new PeriodInfo { Key = "2026-10", Start = new DateTime(2026, 10, 1), End = new DateTime(2026, 10, 31), Granularity = "month" };

        store.Add(job);

        var loaded = store.Get(job.Id);
        Assert.NotNull(loaded);
        Assert.Equal(RenderJob.Queued, loaded!.Status);
        Assert.Equal("2026-10", loaded.Period!.Key);
        Assert.Equal("tpl_test", loaded.TemplateId);
        Assert.True(Math.Abs((loaded.CreatedAt - job.CreatedAt).TotalSeconds) < 2);

        Assert.True(store.Update(job.Id, j =>
        {
            j.Status = RenderJob.Succeeded;
            j.DocxFile = "out.docx";
            j.FinishedAt = DateTime.Now;
        }));

        var finished = store.Get(job.Id)!;
        Assert.Equal(RenderJob.Succeeded, finished.Status);
        Assert.Equal("out.docx", finished.DocxFile);
        Assert.Single(store.List(), j => j.Id == job.Id);
    }

    [Fact]
    public void QueueClaimsEachJobExactlyOnce()
    {
        if (_db is null) return;
        var repo = new PostgresJobRepository(_db, _tenantId);
        var first = NewJob();
        var second = NewJob();
        repo.Save(first);
        repo.Save(second);

        var queueA = new PostgresJobQueue(_db, TimeSpan.FromMilliseconds(50));
        var queueB = new PostgresJobQueue(_db, TimeSpan.FromMilliseconds(50));

        var claimA = queueA.TryClaim();
        var claimB = queueB.TryClaim();
        var claimC = queueA.TryClaim();

        Assert.NotNull(claimA);
        Assert.NotNull(claimB);
        Assert.Null(claimC); // only two jobs were queued
        Assert.NotEqual(claimA!.Value.JobId, claimB!.Value.JobId);
        Assert.Contains(claimA.Value.JobId, new[] { first.Id, second.Id });
        Assert.Contains(claimB.Value.JobId, new[] { first.Id, second.Id });

        // Claiming flips the row to running (and stamps the worker) so nobody else picks it up.
        var claimed = repo.Get(claimA.Value.JobId)!;
        Assert.Equal(RenderJob.Running, claimed.Status);
        Assert.False(string.IsNullOrWhiteSpace(claimed.ClaimedBy));
    }

    [Fact]
    public void DepthReportsQueuedAndRunning()
    {
        if (_db is null) return;
        var repo = new PostgresJobRepository(_db, _tenantId);
        repo.Save(NewJob());
        repo.Save(NewJob());

        var queue = new PostgresJobQueue(_db, TimeSpan.FromMilliseconds(50));
        var before = queue.Depth();
        Assert.Equal(2, before.Queued);
        Assert.Equal(0, before.Running);
        Assert.NotNull(before.OldestQueuedAt);
        Assert.NotNull(before.OldestQueuedSeconds);

        Assert.NotNull(queue.TryClaim());

        var after = queue.Depth();
        Assert.Equal(1, after.Queued);
        Assert.Equal(1, after.Running);
    }

    [Fact]
    public void StaleRunningJobGoesBackToTheQueue()
    {
        if (_db is null) return;
        var repo = new PostgresJobRepository(_db, _tenantId);
        var job = NewJob();
        job.Status = RenderJob.Running;
        job.StartedAt = DateTime.Now.AddHours(-2);
        repo.Save(job);

        var queue = new PostgresJobQueue(_db, TimeSpan.FromMilliseconds(50));
        Assert.True(queue.RecoverStale(TimeSpan.FromMinutes(30)) >= 1);

        var claim = queue.TryClaim();
        Assert.NotNull(claim);
        Assert.Equal(job.Id, claim!.Value.JobId);
    }

    [Fact]
    public void RetentionDeletesOnlyFinishedJobs()
    {
        if (_db is null) return;
        var repo = new PostgresJobRepository(_db, _tenantId);

        var oldFinished = NewJob();
        oldFinished.CreatedAt = DateTime.Now.AddDays(-40);
        oldFinished.Status = RenderJob.Succeeded;

        var oldRunning = NewJob();
        oldRunning.CreatedAt = DateTime.Now.AddDays(-40);
        oldRunning.Status = RenderJob.Running;

        var recentFinished = NewJob();
        recentFinished.Status = RenderJob.Succeeded;

        repo.Save(oldFinished);
        repo.Save(oldRunning);
        repo.Save(recentFinished);

        var removed = repo.DeleteFinishedBefore(DateTime.Now.AddDays(-30));

        Assert.Equal(1, removed);
        Assert.Null(repo.Get(oldFinished.Id));
        Assert.NotNull(repo.Get(oldRunning.Id));
        Assert.NotNull(repo.Get(recentFinished.Id));
    }

    [Fact]
    public void SnapshotRoundTripsAndTrims()
    {
        if (_db is null) return;
        var store = new SnapshotStore(new PostgresSnapshotRepository(_db, _tenantId));

        var snapshot = SnapshotFor("2026-10", new DateTime(2026, 10, 1), 185d);
        store.Save(snapshot);

        var loaded = store.Get(snapshot.Id);
        Assert.NotNull(loaded);
        Assert.Equal("2026-10", loaded!.Period.Key);
        Assert.Equal(185d, loaded.Metrics["m_total"].Value);
        Assert.Equal("城南变", loaded.Tables["tbl_station"].Rows[0][0]);
        Assert.Equal(3d, loaded.Tables["tbl_station"].Rows[0][1]);

        var entry = Assert.Single(store.List("tpl_test"));
        Assert.Equal("2026-10", entry.PeriodKey);
        Assert.Equal(new DateTime(2026, 10, 1), entry.PeriodStart);

        // Three periods, keep the newest two.
        store.Save(SnapshotFor("2026-11", new DateTime(2026, 11, 1), 200d));
        store.Save(SnapshotFor("2026-12", new DateTime(2026, 12, 1), 210d));

        Assert.Equal(1, store.Trim(keepPerTemplate: 2, keepMonths: 24));
        Assert.Equal(2, store.List("tpl_test").Count);
    }

    private RenderJob NewJob() => new()
    {
        Id = "job_test_" + Guid.NewGuid().ToString("N")[..10],
        TenantId = _tenantId,
        TemplateId = "tpl_test",
        Status = RenderJob.Queued,
        Formats = { "docx" }
    };

    private ReportSnapshot SnapshotFor(string periodKey, DateTime start, double total)
    {
        var snapshot = new ReportSnapshot
        {
            TemplateId = "tpl_test",
            TemplateName = "测试模板",
            Period = new PeriodInfo
            {
                Key = periodKey,
                Start = start,
                End = start.AddMonths(1).AddDays(-1),
                Granularity = "month"
            }
        };
        snapshot.Metrics["m_total"] = new SnapshotMetric { Name = "送检总数", Value = total, Display = total.ToString("0") };
        snapshot.Tables["tbl_station"] = new SnapshotTable
        {
            Columns =
            {
                new ColumnInfo { Name = "所属站点", Type = "Text" },
                new ColumnInfo { Name = "数量", Type = "Number" }
            },
            Rows = { new object?[] { "城南变", 3d } }
        };
        return snapshot;
    }

    private void DeleteTenantRows()
    {
        using var connection = _db!.Open();
        foreach (var table in new[] { "render_job", "snapshot" })
        {
            using var command = new NpgsqlCommand($"delete from {table} where tenant_id = @tenant", connection);
            command.Parameters.AddWithValue("@tenant", _tenantId);
            command.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        if (_db is null) return;
        try { DeleteTenantRows(); } catch { /* best effort, ids are unique per run */ }
    }
}
