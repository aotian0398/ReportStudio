using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Uploaded xlsx / sqlite files are datasource inputs. The retention sweep must never
/// delete a file a datasource still points at, no matter how old it is.
/// </summary>
public sealed class RetentionTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;
    private readonly ReportStore _store;
    private readonly FileBlobStore _blobs;
    private readonly LocalDataFileStore _files;
    private readonly DateTime _cutoff = DateTime.Now.AddDays(-7);

    public RetentionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "retention-" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(Path.Combine(_root, "data"));
        _store = new ReportStore(_paths);
        _blobs = new FileBlobStore(_paths);
        _files = new LocalDataFileStore(_paths);
    }

    [Fact]
    public void ReferencedUpload_IsKeptAndCounted()
    {
        var used = CreateFile("data/uploads/used.xlsx", old: true);
        AddSource("ds_used", "data/uploads/used.xlsx");

        var result = Sweep();

        Assert.Equal(0, result.Removed);
        Assert.Equal(1, result.Kept);
        Assert.True(File.Exists(used));
    }

    [Fact]
    public void OrphanedUpload_IsRemoved()
    {
        var orphan = CreateFile("data/uploads/orphan.xlsx", old: true);
        AddSource("ds_used", "data/uploads/used.xlsx");
        CreateFile("data/uploads/used.xlsx", old: true);

        var result = Sweep();

        Assert.Equal(1, result.Removed);
        Assert.False(File.Exists(orphan));
    }

    [Fact]
    public void RecentUnreferencedUpload_IsLeftAlone()
    {
        var recent = CreateFile("data/uploads/recent.xlsx", old: false);

        var result = Sweep();

        Assert.Equal(0, result.Removed);
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void BackslashSeparators_AreStillRecognised()
    {
        var used = CreateFile("data/uploads/used.xlsx", old: true);
        AddSource("ds_used", @"data\uploads\used.xlsx");

        var result = Sweep();

        Assert.Equal(0, result.Removed);
        Assert.True(File.Exists(used));
    }

    [Fact]
    public void MergedExtraFiles_AreKept()
    {
        var extra = CreateFile("data/uploads/extra.xlsx", old: true);
        AddSource("ds_merged", "data/uploads/main.xlsx", extraFiles: new List<string> { "data/uploads/extra.xlsx" });
        CreateFile("data/uploads/main.xlsx", old: true);

        var result = Sweep();

        Assert.Equal(0, result.Removed);
        Assert.Equal(2, result.Kept);
        Assert.True(File.Exists(extra));
    }

    [Fact]
    public void SqliteFileFromConnectionString_IsKept()
    {
        var db = CreateFile("data/uploads/db.sqlite", old: true);
        _store.DataSources.Add(new DataSourceDefinition
        {
            Id = "ds_sqlite",
            Name = "SQLite 数据源",
            Type = "sqlite",
            ConnectionString = "Data Source=data/uploads/db.sqlite"
        });

        var result = Sweep();

        Assert.Equal(0, result.Removed);
        Assert.True(File.Exists(db));
    }

    [Fact]
    public void SqliteFileFromSharedConnectionProfile_IsKept()
    {
        var db = CreateFile("data/uploads/shared.sqlite", old: true);
        _store.DatabaseConnections.Add(new DatabaseConnection
        {
            Id = "conn_shared",
            Name = "共享 SQLite 连接",
            Type = "sqlite",
            FilePath = "data/uploads/shared.sqlite"
        });
        _store.DataSources.Add(new DataSourceDefinition
        {
            Id = "ds_shared_sqlite",
            Name = "使用共享连接的数据源",
            Type = "sqlite",
            ConnectionId = "conn_shared"
        });

        var result = Sweep();

        Assert.Equal(0, result.Removed);
        Assert.True(File.Exists(db));
    }

    [Fact]
    public void SharedConnectionProfileFile_IsKeptEvenBeforeADatasourceUsesIt()
    {
        var db = CreateFile("data/uploads/profile-only.sqlite", old: true);
        _store.DatabaseConnections.Add(new DatabaseConnection
        {
            Id = "conn_only",
            Name = "只有连接配置",
            Type = "sqlite",
            ConnectionString = "Data Source=data/uploads/profile-only.sqlite"
        });

        var result = Sweep();

        Assert.Equal(0, result.Removed);
        Assert.True(File.Exists(db));
    }

    [Fact]
    public void PathOutsideTenantRoot_IsIgnoredInsteadOfThrowing()
    {
        AddSource("ds_outside", "../../outside.xlsx");
        CreateFile("data/uploads/orphan.xlsx", old: true);

        var result = Sweep();

        Assert.Equal(1, result.Removed);
    }

    [Fact]
    public void MissingUploadsDirectory_ReturnsZero()
    {
        Directory.Delete(_paths.UploadsDir, true);

        var result = Sweep();

        Assert.Equal(0, result.Removed);
        Assert.Equal(0, result.Kept);
    }

    private PurgeResult Sweep() =>
        RetentionPolicy.Purge(_blobs, BlobArea.Upload, _cutoff,
            RetentionPolicy.ReferencedUploads(_store, _files));

    private void AddSource(string id, string filePath, List<string>? extraFiles = null) =>
        _store.DataSources.Add(new DataSourceDefinition
        {
            Id = id,
            Name = id,
            Type = "excel",
            FilePath = filePath,
            ExtraFiles = extraFiles ?? new List<string>()
        });

    private string CreateFile(string relative, bool old)
    {
        var full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "x");
        if (old) File.SetLastWriteTimeUtc(full, DateTime.UtcNow.AddDays(-40));
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* temp files may still be mapped */ }
    }
}
