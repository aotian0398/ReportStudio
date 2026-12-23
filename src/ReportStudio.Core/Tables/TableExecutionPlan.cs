namespace ReportStudio.Tables;

/// <summary>Describes which execution path a structured table definition will take.</summary>
public sealed class TableExecutionPlan
{
    /// <summary>source-sql | parquet-extract | legacy-memory</summary>
    public string Mode { get; set; } = "legacy-memory";
    public string Summary { get; set; } = "";
    public List<string> Sources { get; set; } = new();
    public string? Sql { get; set; }
    public List<string> Notes { get; set; } = new();
}
