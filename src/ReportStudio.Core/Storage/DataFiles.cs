namespace ReportStudio.Storage;

/// <summary>
/// A file leased for reading: valid only until disposed. The local implementation hands out
/// the real path; an object-storage implementation downloads to a temp file and deletes it
/// on dispose, so callers keep working with plain paths (ClosedXML, SQLite, Word COM).
/// </summary>
public interface IDataFileLease : IDisposable
{
    string Path { get; }

    /// <summary>True when the lease owns a downloaded temp copy.</summary>
    bool IsTemporary { get; }
}

/// <summary>
/// Resolves datasource file references — <c>data/uploads/x.xlsx</c>, <c>samples/x.xlsx</c>,
/// a database file, or an absolute path inside the tenant — into something readable.
/// </summary>
public interface IDataFileStore
{
    bool Exists(string reference);

    DateTime? LastWriteTime(string reference);

    long? Size(string reference);

    /// <summary>Leases the file for reading; the path is valid until the lease is disposed.</summary>
    IDataFileLease Lease(string reference);

    /// <summary>
    /// True when the reference points at an uploaded file (the <c>Upload</c> blob area).
    /// Retention treats those as datasource inputs and never deletes them.
    /// </summary>
    bool TryGetUploadName(string reference, out string name);

    /// <summary>
    /// Stable identity of this store's data root for cross-request read caches (e.g. the tenant
    /// root path). Null disables cross-instance sharing for stores that cannot provide one.
    /// </summary>
    string? CacheScope => null;
}

/// <summary>Tenant files as they are laid out on disk (the current deployment model).</summary>
public sealed class LocalDataFileStore : IDataFileStore
{
    private readonly AppPaths _paths;

    public LocalDataFileStore(AppPaths paths) => _paths = paths;

    public string CacheScope => _paths.Root;

    public bool Exists(string reference) => Resolve(reference) is not null;

    public DateTime? LastWriteTime(string reference)
    {
        var info = Info(reference);
        return info?.LastWriteTime;
    }

    public long? Size(string reference) => Info(reference)?.Length;

    public IDataFileLease Lease(string reference)
    {
        var path = Resolve(reference)
                   ?? throw new FileNotFoundException($"数据源文件不存在：{reference}", reference);
        return new LocalLease(path);
    }

    public bool TryGetUploadName(string reference, out string name)
    {
        name = "";
        var path = Resolve(reference);
        if (path is null) return false;

        var uploads = _paths.UploadsDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(uploads, StringComparison.OrdinalIgnoreCase)) return false;

        name = Path.GetFileName(path);
        return name.Length > 0;
    }

    private FileInfo? Info(string reference)
    {
        var path = Resolve(reference);
        if (path is null) return null;
        var info = new FileInfo(path);
        return info.Exists ? info : null;
    }

    /// <summary>Resolves inside the tenant root; null when missing or outside the workspace.</summary>
    private string? Resolve(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        try
        {
            var path = _paths.Resolve(reference);
            return File.Exists(path) ? path : null;
        }
        catch (InvalidOperationException)
        {
            return null; // ../ traversal or a path outside the tenant
        }
    }

    private sealed class LocalLease : IDataFileLease
    {
        public LocalLease(string path) => Path = path;

        public string Path { get; }

        public bool IsTemporary => false;

        public void Dispose()
        {
            // Nothing to clean up: the path is the tenant's own file.
        }
    }
}
