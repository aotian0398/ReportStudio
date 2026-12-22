using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Storage;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Datasource file access goes through <see cref="IDataFileStore"/>, which leases a path.
/// The local store hands out the real file; a remote store can copy to a temp file and
/// delete it when the lease is disposed — the reading code must not care which.
/// </summary>
public sealed class DataFileStoreTests : IDisposable
{
    private readonly TestEnv _env;

    public DataFileStoreTests() => _env = new TestEnv();

    [Fact]
    public void LocalStoreResolvesReferencesAndLeasesTheRealFile()
    {
        var store = new LocalDataFileStore(_env.Paths);

        Assert.True(store.Exists("samples/测试明细.xlsx"));
        Assert.False(store.Exists("samples/missing.xlsx"));
        Assert.False(store.Exists("../../escape.xlsx"));
        Assert.NotNull(store.LastWriteTime("samples/测试明细.xlsx"));
        Assert.True(store.Size("samples/测试明细.xlsx") > 0);

        using var lease = store.Lease("samples/测试明细.xlsx");
        Assert.True(File.Exists(lease.Path));
        Assert.False(lease.IsTemporary);
        Assert.Equal(Path.Combine(_env.Root, "samples", "测试明细.xlsx"), lease.Path);
    }

    [Fact]
    public void LeaseOfAMissingFileThrows()
    {
        var store = new LocalDataFileStore(_env.Paths);
        Assert.Throws<FileNotFoundException>(() => store.Lease("samples/missing.xlsx"));
    }

    [Fact]
    public void UploadsAreRecognisedSamplesAreNot()
    {
        var store = new LocalDataFileStore(_env.Paths);
        var uploaded = Path.Combine(_env.Paths.UploadsDir, "20260101_upload.xlsx");
        Directory.CreateDirectory(_env.Paths.UploadsDir);
        File.WriteAllBytes(uploaded, new byte[] { 1 });

        Assert.True(store.TryGetUploadName("data/uploads/20260101_upload.xlsx", out var name));
        Assert.Equal("20260101_upload.xlsx", name);
        Assert.False(store.TryGetUploadName("samples/测试明细.xlsx", out _));
        Assert.False(store.TryGetUploadName("../../escape.xlsx", out _));
    }

    [Fact]
    public void ReadingThroughATempCopyingStoreWorks()
    {
        var fake = new TempCopyDataFileStore(_env.Paths);
        var xlsx = new XlsxService(fake);

        var table = xlsx.Read(_env.Store.DataSources.Single(d => d.Id == TestEnv.SourceId));

        Assert.Equal(3, table.Rows.Count);
        Assert.True(fake.LeasesCreated >= 1);
        Assert.Equal(fake.LeasesCreated, fake.LeasesDisposed);
        Assert.All(fake.TemporaryPaths, path => Assert.False(File.Exists(path)));
    }

    [Fact]
    public void SharedReadCacheDoesNotCrossDataRootsWithTheSameSignature()
    {
        using var envA = new TestEnv();
        using var envB = new TestEnv();
        var pathA = Path.Combine(envA.Root, "samples", "测试明细.xlsx");
        var pathB = Path.Combine(envB.Root, "samples", "测试明细.xlsx");
        File.Copy(pathA, pathB, overwrite: true);
        var stamp = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(pathA, stamp);
        File.SetLastWriteTimeUtc(pathB, stamp);

        var dsA = envA.Store.DataSources.Single(d => d.Id == TestEnv.SourceId);
        var dsB = envB.Store.DataSources.Single(d => d.Id == TestEnv.SourceId);
        // First read populates the process-wide cache under envA's data root.
        Assert.Equal(3, new XlsxService(new LocalDataFileStore(envA.Paths)).Read(dsA).Rows.Count);

        var storeB = new CountingStore(new LocalDataFileStore(envB.Paths));
        var tableB = new XlsxService(storeB).Read(dsB);
        Assert.Equal(3, tableB.Rows.Count);
        Assert.Equal(1, storeB.Leases);
    }

    [Fact]
    public void MissingFileSurfacesAsFileNotFound()
    {
        var source = new DataSourceDefinition
        {
            Id = "ds_missing",
            Name = "缺失文件",
            FilePath = "samples/missing.xlsx",
            Sheet = "明细"
        };

        Assert.Throws<FileNotFoundException>(() => new XlsxService(_env.Files).Read(source));
    }

    private sealed class CountingStore : IDataFileStore
    {
        private readonly IDataFileStore _inner;

        public CountingStore(IDataFileStore inner) => _inner = inner;

        public int Leases { get; private set; }

        public string? CacheScope => _inner.CacheScope;

        public bool Exists(string reference) => _inner.Exists(reference);

        public DateTime? LastWriteTime(string reference) => _inner.LastWriteTime(reference);

        public long? Size(string reference) => _inner.Size(reference);

        public bool TryGetUploadName(string reference, out string name) => _inner.TryGetUploadName(reference, out name);

        public IDataFileLease Lease(string reference)
        {
            Leases++;
            return _inner.Lease(reference);
        }
    }

    /// <summary>Simulates an object-storage backend: every lease is a downloaded temp copy.</summary>
    private sealed class TempCopyDataFileStore : IDataFileStore
    {
        private readonly LocalDataFileStore _local;

        public TempCopyDataFileStore(AppPaths paths) => _local = new LocalDataFileStore(paths);

        public int LeasesCreated { get; private set; }

        public int LeasesDisposed { get; private set; }

        public List<string> TemporaryPaths { get; } = new();

        public bool Exists(string reference) => _local.Exists(reference);

        public DateTime? LastWriteTime(string reference) => _local.LastWriteTime(reference);

        public long? Size(string reference) => _local.Size(reference);

        public bool TryGetUploadName(string reference, out string name) => _local.TryGetUploadName(reference, out name);

        public IDataFileLease Lease(string reference)
        {
            using var source = _local.Lease(reference);
            var directory = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "leases");
            Directory.CreateDirectory(directory);
            var temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + Path.GetExtension(source.Path));
            File.Copy(source.Path, temp);

            LeasesCreated++;
            TemporaryPaths.Add(temp);
            return new TempLease(temp, () => LeasesDisposed++);
        }

        private sealed class TempLease : IDataFileLease
        {
            private readonly Action _onDispose;

            public TempLease(string path, Action onDispose)
            {
                Path = path;
                _onDispose = onDispose;
            }

            public string Path { get; }

            public bool IsTemporary => true;

            public void Dispose()
            {
                try { File.Delete(Path); } catch { /* best effort */ }
                _onDispose();
            }
        }
    }

    public void Dispose() => _env.Dispose();
}
