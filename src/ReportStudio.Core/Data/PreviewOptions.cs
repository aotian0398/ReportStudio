namespace ReportStudio.Data;

/// <summary>
/// Limits for data source previews. A preview must never try to materialise a whole large
/// source just to show the first few rows.
/// </summary>
public sealed class PreviewOptions
{
    /// <summary>Maximum time a preview may spend talking to the source database.</summary>
    public int TimeoutSeconds { get; set; } = 20;

    /// <summary>
    /// Upper bound on source rows scanned when a preview needs post-read transforms that cannot
    /// be pushed down (for example a DuckDB row-filter SQL). Beyond this the preview is truncated
    /// and a warning explains that the result may be incomplete.
    /// </summary>
    public int MaxScanRows { get; set; } = 50_000;

    /// <summary>Default ADO.NET command timeout for source database queries.</summary>
    public int CommandTimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// When a database preview misses the extract cache, enqueue a background Parquet extract
    /// build so later previews read from DuckDB instead of the source database.
    /// </summary>
    public bool AutoBuildExtract { get; set; } = true;

    /// <summary>
    /// Minimum number of source rows before a preview miss triggers a background extract build.
    /// Small sources are cheaper to preview directly; 0 or negative keeps the old behaviour
    /// (build for every eligible source). Manual refresh / prewarm / table access still works.
    /// </summary>
    public int AutoBuildExtractMinRows { get; set; } = 5000;
}
