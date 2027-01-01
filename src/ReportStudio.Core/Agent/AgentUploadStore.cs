using System.Text.RegularExpressions;

namespace ReportStudio.Agent;

/// <summary>
/// Short-lived storage for reference images attached to an AI conversation turn. Files live in
/// the tenant's temp directory (never inside a report or the saved dashboard definitions) and are
/// cleaned up after a day. The parsed design spec is cached next to the image so follow-up mapping
/// corrections do not call the vision model again.
/// </summary>
public sealed class AgentUploadStore
{
    private static readonly Regex IdPattern = new("^img_[a-z0-9]{8,32}$", RegexOptions.Compiled);
    private static readonly Regex DocIdPattern = new("^doc_[a-z0-9]{8,32}$", RegexOptions.Compiled);
    private static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".webp" };
    private static readonly string[] DocumentExtensions = { ".docx", ".pptx", ".xlsx", ".xlsm", ".html", ".htm" };
    private const int RetentionHours = 24;
    private readonly string _dir;

    public AgentUploadStore(string tempDir)
    {
        _dir = Path.Combine(tempDir, "agent-uploads");
        Directory.CreateDirectory(_dir);
    }

    public string DirectoryPath => _dir;

    /// <summary>Stores image bytes under a fresh upload id and returns that id, path and extension.</summary>
    public (string UploadId, string Path, string Extension) Save(byte[] bytes, string extension)
    {
        var ext = (extension ?? "").Trim().ToLowerInvariant();
        if (ext == ".jpeg") ext = ".jpg";
        if (!Extensions.Contains(ext)) throw new InvalidOperationException("不支持的图片类型");
        Cleanup();
        var id = "img_" + Guid.NewGuid().ToString("N")[..16];
        var path = Path.Combine(_dir, id + ext);
        File.WriteAllBytes(path, bytes);
        return (id, path, ext);
    }

    /// <summary>Absolute path of the stored image for an upload id, or null when missing or malformed.</summary>
    public string? FindImage(string? uploadId)
    {
        var id = NormalizeId(uploadId);
        if (id is null) return null;
        foreach (var ext in Extensions)
        {
            var path = Path.Combine(_dir, id + ext);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    public static bool IsDocumentExtension(string? extension) =>
        DocumentExtensions.Contains((extension ?? "").Trim().ToLowerInvariant());

    /// <summary>Stores a legacy report/template document for a short-lived migration turn.</summary>
    public (string UploadId, string Path, string Extension) SaveDocument(byte[] bytes, string extension)
    {
        var ext = (extension ?? "").Trim().ToLowerInvariant();
        if (!DocumentExtensions.Contains(ext)) throw new InvalidOperationException("不支持的文档类型");
        Cleanup();
        var id = "doc_" + Guid.NewGuid().ToString("N")[..16];
        var path = Path.Combine(_dir, id + ext);
        File.WriteAllBytes(path, bytes);
        return (id, path, ext);
    }

    /// <summary>Absolute path of a stored document for a document upload id, or null.</summary>
    public string? FindDocument(string? uploadId) => FindDocument(uploadId, out _);

    public string? FindDocument(string? uploadId, out string extension)
    {
        extension = "";
        var id = (uploadId ?? "").Trim().ToLowerInvariant();
        if (!DocIdPattern.IsMatch(id)) return null;
        foreach (var ext in DocumentExtensions)
        {
            var path = Path.Combine(_dir, id + ext);
            if (!File.Exists(path)) continue;
            extension = ext;
            return path;
        }
        return null;
    }

    /// <summary>Returns a stored image or document path and its kind ("image" | "document").</summary>
    public string? FindAny(string? uploadId, out string kind, out string extension)
    {
        kind = "";
        extension = "";
        var image = FindImage(uploadId);
        if (image is not null)
        {
            kind = "image";
            extension = Path.GetExtension(image).ToLowerInvariant();
            return image;
        }
        var document = FindDocument(uploadId, out extension);
        if (document is not null) kind = "document";
        return document;
    }

    /// <summary>Cached design spec JSON for an upload (written after a successful vision analysis).</summary>
    public string? LoadSpec(string? uploadId)
    {
        var id = NormalizeId(uploadId);
        if (id is null) return null;
        var path = Path.Combine(_dir, id + ".spec.json");
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch
        {
            return null;
        }
    }

    public void SaveSpec(string? uploadId, string json)
    {
        var id = NormalizeId(uploadId);
        if (id is null) return;
        try
        {
            File.WriteAllText(Path.Combine(_dir, id + ".spec.json"), json);
        }
        catch
        {
            // A cache write failure only means the next call asks the vision model again.
        }
    }

    public static string ContentType(string pathOrExtension)
    {
        var ext = Path.GetExtension(pathOrExtension).ToLowerInvariant();
        return ext switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            _ => "image/jpeg"
        };
    }

    /// <summary>Magic-byte check so a renamed non-image file is rejected before it reaches the model.</summary>
    public static bool LooksLikeImage(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47) return true;
        if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF) return true;
        if (head.Length >= 12 && head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F' &&
            head[8] == 'W' && head[9] == 'E' && head[10] == 'B' && head[11] == 'P') return true;
        return false;
    }

    private static string? NormalizeId(string? uploadId)
    {
        var id = (uploadId ?? "").Trim().ToLowerInvariant();
        return IdPattern.IsMatch(id) ? id : null;
    }

    private void Cleanup()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddHours(-RetentionHours);
            foreach (var file in Directory.EnumerateFiles(_dir))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    try { File.Delete(file); } catch { /* best effort */ }
                }
            }
        }
        catch
        {
            // Cleanup is best effort and must never block an upload.
        }
    }
}
