using ReportStudio.Storage;

namespace ReportStudio.BiAgent;

/// <summary>
/// File access for a standalone workspace. Unlike the tenant-scoped store used by the web host,
/// a desktop BI workspace may read a database file the user registered anywhere on this machine
/// (for example a SQLite database in another folder). Relative references resolve against the
/// workspace root; absolute references are leased as-is.
/// </summary>
public sealed class BiWorkspaceFileStore : IDataFileStore
{
    private readonly string _root;
    private readonly string _uploadsDir;

    public BiWorkspaceFileStore(string workspaceRoot, AppPaths paths)
    {
        _root = Path.GetFullPath(workspaceRoot);
        _uploadsDir = Path.GetFullPath(paths.UploadsDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    public string CacheScope => _root;

    public bool Exists(string reference) => Resolve(reference) is { } path && File.Exists(path);

    public DateTime? LastWriteTime(string reference) =>
        Resolve(reference) is { } path && File.Exists(path) ? File.GetLastWriteTime(path) : null;

    public long? Size(string reference) =>
        Resolve(reference) is { } path && File.Exists(path) ? new FileInfo(path).Length : null;

    public IDataFileLease Lease(string reference)
    {
        var path = Resolve(reference);
        if (path is null || !File.Exists(path))
            throw new FileNotFoundException($"文件不存在：{reference}", reference);
        return new LocalLease(path);
    }

    public bool TryGetUploadName(string reference, out string name)
    {
        name = "";
        var path = Resolve(reference);
        if (path is null || !path.StartsWith(_uploadsDir, StringComparison.OrdinalIgnoreCase)) return false;
        name = Path.GetFileName(path);
        return name.Length > 0;
    }

    public string? Resolve(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        try
        {
            var text = reference.Trim().Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            return Path.IsPathRooted(text) ? Path.GetFullPath(text) : Path.GetFullPath(Path.Combine(_root, text));
        }
        catch
        {
            return null;
        }
    }

    private sealed class LocalLease : IDataFileLease
    {
        public LocalLease(string path) => Path = path;
        public string Path { get; }
        public bool IsTemporary => false;
        public void Dispose() { }
    }
}
