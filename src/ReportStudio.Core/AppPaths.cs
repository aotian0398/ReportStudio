namespace ReportStudio;

public sealed class AppPaths
{
    public string Root { get; }
    public string DataDir { get; }
    public string TemplatesDir { get; }
    public string UploadsDir { get; }
    public string ReportsDir { get; }
    public string TempDir { get; }
    public string ImagesDir { get; }
    /// <summary>Persistent Parquet extracts (columnar cache) for this tenant.</summary>
    public string ExtractsDir { get; }

    public AppPaths(string dataDir)
    {
        DataDir = Path.GetFullPath(dataDir);
        Root = Path.GetFullPath(Path.Combine(DataDir, ".."));
        TemplatesDir = Path.Combine(DataDir, "templates");
        UploadsDir = Path.Combine(DataDir, "uploads");
        ReportsDir = Path.Combine(DataDir, "reports");
        TempDir = Path.Combine(DataDir, "tmp");
        ImagesDir = Path.Combine(DataDir, "images");
        ExtractsDir = Path.Combine(DataDir, "extracts");
        foreach (var dir in new[] { DataDir, TemplatesDir, UploadsDir, ReportsDir, TempDir, ImagesDir, ExtractsDir })
            Directory.CreateDirectory(dir);
    }

    public string Resolve(string path)
    {
        // Configs written on Windows store "uploads\file.xlsx"; accept both separators so the
        // same data folder can be moved between Windows and Linux.
        var input = NormalizeSeparators(path);

        var full = Path.IsPathRooted(input)
            ? Path.GetFullPath(input)
            : Path.GetFullPath(Path.Combine(Root, input));

        // Tenant data must stay inside its own root; blocks ../ traversal from API input.
        var root = Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.Equals(Root, StringComparison.OrdinalIgnoreCase) &&
            !full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"路径超出工作区：{path}");
        return full;
    }

    /// <summary>Paths of one tenant's data directory: <c>{dataRoot}/tenants/{tenantId}/data</c>.</summary>
    public static AppPaths ForTenant(string dataRoot, string tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId) ||
            !tenantId.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-'))
            throw new ArgumentException($"非法的租户 ID：{tenantId}", nameof(tenantId));

        return new AppPaths(Path.Combine(Path.GetFullPath(dataRoot), "tenants", tenantId, "data"));
    }

    public string TemplatePath(Models.TemplateDefinition template) =>
        Path.Combine(TemplatesDir, template.FileName);

    public string ToRelative(string path)
    {
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) return full;
        // Always store with '/' so datasource files stay portable across platforms.
        return Path.GetRelativePath(Root, full).Replace(Path.DirectorySeparatorChar, '/');
    }

    private static string NormalizeSeparators(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        return path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
    }
}
