namespace ReportStudio.Storage;

/// <summary>The four kinds of file a tenant owns.</summary>
public enum BlobArea
{
    /// <summary>Uploaded docx / html / pptx templates.</summary>
    Template,

    /// <summary>Generated reports (docx / pdf / html / pptx).</summary>
    Report,

    /// <summary>Images used by dashboard cards.</summary>
    Image,

    /// <summary>Uploaded data files (xlsx / sqlite).</summary>
    Upload,

    /// <summary>Render scratch files (a local temp directory, never shared between nodes).</summary>
    Temp
}

public sealed record BlobInfo(string Name, long Size, DateTime LastWriteTime);

/// <summary>
/// Tenant files behind one seam. The current implementation is a shared local directory
/// (<see cref="FileBlobStore"/>); an object-storage implementation (S3 / MinIO) plugs in here
/// once the renderers take leased paths instead of <see cref="IBlobStore.LocalPath"/>.
/// </summary>
public interface IBlobStore
{
    bool Exists(BlobArea area, string name);

    byte[] ReadAll(BlobArea area, string name);

    Stream OpenRead(BlobArea area, string name);

    void Write(BlobArea area, string name, byte[] content);

    void WriteText(BlobArea area, string name, string text);

    void Delete(BlobArea area, string name);

    /// <summary>Lists the area, optionally filtered by a glob such as <c>*.docx</c>.</summary>
    IReadOnlyList<BlobInfo> List(BlobArea area, string? searchPattern = null);

    DateTime? LastWriteTime(BlobArea area, string name);

    long? Size(BlobArea area, string name);

    /// <summary>
    /// Local path for components that need a real file (Word COM, ClosedXML, OpenXml).
    /// A remote implementation cannot satisfy this, so those components must move to a
    /// lease/stream API before object storage is enabled.
    /// </summary>
    string LocalPath(BlobArea area, string name);
}

/// <summary>Blobs in the tenant's data directory: templates / reports / images / uploads.</summary>
public sealed class FileBlobStore : IBlobStore
{
    private readonly AppPaths _paths;

    public FileBlobStore(AppPaths paths) => _paths = paths;

    public bool Exists(BlobArea area, string name) => File.Exists(PathFor(area, name));

    public byte[] ReadAll(BlobArea area, string name) => File.ReadAllBytes(PathFor(area, name));

    public Stream OpenRead(BlobArea area, string name) =>
        new FileStream(PathFor(area, name), FileMode.Open, FileAccess.Read, FileShare.Read);

    public void Write(BlobArea area, string name, byte[] content)
    {
        var path = PathFor(area, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    public void WriteText(BlobArea area, string name, string text)
    {
        var path = PathFor(area, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
    }

    public void Delete(BlobArea area, string name)
    {
        var path = PathFor(area, name);
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // Locked file (for example Word holding a temp copy): retried by the next sweep.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public IReadOnlyList<BlobInfo> List(BlobArea area, string? searchPattern = null)
    {
        var directory = DirectoryFor(area);
        if (!Directory.Exists(directory)) return Array.Empty<BlobInfo>();

        return new DirectoryInfo(directory)
            .EnumerateFiles(string.IsNullOrWhiteSpace(searchPattern) ? "*" : searchPattern)
            .Select(file => new BlobInfo(file.Name, file.Length, file.LastWriteTime))
            .OrderByDescending(info => info.LastWriteTime)
            .ToList();
    }

    public DateTime? LastWriteTime(BlobArea area, string name)
    {
        var info = new FileInfo(PathFor(area, name));
        return info.Exists ? info.LastWriteTime : null;
    }

    public long? Size(BlobArea area, string name)
    {
        var info = new FileInfo(PathFor(area, name));
        return info.Exists ? info.Length : null;
    }

    public string LocalPath(BlobArea area, string name) => PathFor(area, name);

    private string DirectoryFor(BlobArea area) => area switch
    {
        BlobArea.Template => _paths.TemplatesDir,
        BlobArea.Report => _paths.ReportsDir,
        BlobArea.Image => _paths.ImagesDir,
        BlobArea.Upload => _paths.UploadsDir,
        BlobArea.Temp => _paths.TempDir,
        _ => throw new ArgumentOutOfRangeException(nameof(area), area, null)
    };

    /// <summary>Blob names are plain file names; separators and traversal are rejected.</summary>
    private string PathFor(BlobArea area, string name)
    {
        var file = (name ?? "").Trim();
        if (file.Length == 0 || file != Path.GetFileName(file) || file.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException($"非法的文件名：{name}", nameof(name));
        return Path.Combine(DirectoryFor(area), file);
    }
}
