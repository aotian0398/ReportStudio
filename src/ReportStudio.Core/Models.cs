using System.Globalization;
using System.Text.Json.Serialization;

namespace ReportStudio.Models;

public static class ProjectDefaults
{
    public const string DefaultName = "默认项目";

    public static string Normalize(string? value)
    {
        var name = (value ?? "").Trim();
        return name.Length == 0 ? DefaultName : name.Length > 40 ? name[..40] : name;
    }
}

/// <summary>
/// A project groups datasources / metrics / tables / templates / dashboards. The name is the
/// identity (id == name), so existing definitions that store a project name keep working and the
/// UI can show readable chips; renaming a project rewrites its definitions in one server-side step.
/// </summary>
/// <summary>
/// Configurable day / week / month reporting cycle for a project. Each cycle has its own
/// boundary time-of-day: day runs from its boundary to the same time next day; week starts on
/// <see cref="WeekStartDay"/> at <see cref="WeekBoundaryTime"/>; month starts on
/// <see cref="MonthStartDay"/> (clamped to month end) at <see cref="MonthBoundaryTime"/>.
/// </summary>
public sealed class PeriodCycleDefinition
{
    /// <summary>Day cycle boundary time-of-day (HH:mm); "07:00" means 07:00–next day 07:00.</summary>
    public string DayBoundaryTime { get; set; } = "00:00";

    /// <summary>ISO weekday of the week cycle start: 1=Monday ... 7=Sunday.</summary>
    public int WeekStartDay { get; set; } = 1;

    /// <summary>Week cycle boundary time-of-day (HH:mm).</summary>
    public string WeekBoundaryTime { get; set; } = "00:00";

    /// <summary>Day of month the month cycle starts on (1–31; clamped to the month's last day).</summary>
    public int MonthStartDay { get; set; } = 1;

    /// <summary>Month cycle boundary time-of-day (HH:mm).</summary>
    public string MonthBoundaryTime { get; set; } = "00:00";

    public PeriodCycleDefinition Clone() => new()
    {
        DayBoundaryTime = DayBoundaryTime,
        WeekStartDay = WeekStartDay,
        WeekBoundaryTime = WeekBoundaryTime,
        MonthStartDay = MonthStartDay,
        MonthBoundaryTime = MonthBoundaryTime,
    };

    public static bool TryParseBoundaryTime(string? text, out TimeSpan time, out string normalized)
    {
        time = default;
        normalized = "00:00";
        var raw = (text ?? "").Trim();
        if (raw.Length == 0) return false;
        if (!TimeSpan.TryParseExact(raw, @"hh\:mm", CultureInfo.InvariantCulture, out time) &&
            !TimeSpan.TryParseExact(raw, @"h\:mm", CultureInfo.InvariantCulture, out time))
            return false;
        if (time < TimeSpan.Zero || time >= TimeSpan.FromDays(1)) return false;
        normalized = $"{time.Hours:00}:{time.Minutes:00}";
        return true;
    }

    public static string? Validate(PeriodCycleDefinition? cycle)
    {
        if (cycle is null) return "周期配置不能为空";
        if (!TryParseBoundaryTime(cycle.DayBoundaryTime, out _, out _) ||
            !TryParseBoundaryTime(cycle.WeekBoundaryTime, out _, out _) ||
            !TryParseBoundaryTime(cycle.MonthBoundaryTime, out _, out _))
            return "周期切分时刻格式应为 HH:mm（00:00–23:59）";
        if (cycle.WeekStartDay is < 1 or > 7)
            return "周周期起始日必须在 1–7 之间（1=周一，7=周日）";
        if (cycle.MonthStartDay is < 1 or > 31)
            return "月周期起始日必须在 1–31 之间";
        return null;
    }

    public static PeriodCycleDefinition Normalize(PeriodCycleDefinition? cycle)
    {
        if (cycle is null) return new PeriodCycleDefinition();
        static string Time(string? text) =>
            TryParseBoundaryTime(text, out _, out var normalized) ? normalized : "00:00";
        return new PeriodCycleDefinition
        {
            DayBoundaryTime = Time(cycle.DayBoundaryTime),
            WeekStartDay = Math.Clamp(cycle.WeekStartDay, 1, 7),
            WeekBoundaryTime = Time(cycle.WeekBoundaryTime),
            MonthStartDay = Math.Clamp(cycle.MonthStartDay, 1, 31),
            MonthBoundaryTime = Time(cycle.MonthBoundaryTime),
        };
    }
}

public sealed class ProjectDefinition : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>Configurable day / week / month reporting cycle (defaults: 00:00, Monday, 1st).</summary>
    public PeriodCycleDefinition PeriodCycle { get; set; } = new();

    /// <summary>Kept for <see cref="IDefinition"/>; a project belongs to no project.</summary>
    public string Project { get; set; } = "";

    /// <summary>Kept for <see cref="IDefinition"/>; projects are the top level, so this is unused.</summary>
    public string? Folder { get; set; }

    public int Version { get; set; }
    public int SchemaVersion { get; set; } = DefinitionSchema.CurrentVersion;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// A named, typed parameter owned by a project. Datasource / metric / table SQL references it
/// as <c>{{p:Name}}</c>; the type decides how the value is rendered in SQL and which input the
/// dashboard shows.
/// </summary>
public sealed class ParameterDefinition : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;

    /// <summary>Folder inside the project; null / empty means 未分类.</summary>
    public string? Folder { get; set; }

    /// <summary>number | text | bool | date | enum</summary>
    public string Type { get; set; } = "text";

    public string? DefaultValue { get; set; }

    /// <summary>When true an empty value means "no filter": conditions using it are dropped from WHERE fragments.</summary>
    public bool Optional { get; set; }

    /// <summary>Allowed values when <see cref="Type"/> is enum.</summary>
    public List<string> Options { get; set; } = new();

    /// <summary>manual | datasource — where an enum's options come from.</summary>
    public string? OptionsSource { get; set; } = "manual";

    /// <summary>Datasource whose column supplies the enum options (OptionsSource = datasource).</summary>
    public string? OptionsSourceId { get; set; }

    /// <summary>Column of <see cref="OptionsSourceId"/> whose distinct values are the options.</summary>
    public string? OptionsField { get; set; }

    /// <summary>Cap for distinct values read from the datasource (default 200).</summary>
    public int OptionsLimit { get; set; } = 200;

    /// <summary>
    /// Optional WHERE fragment applied to the option source. May reference other parameters
    /// through <c>{{p:name}}</c> so dependent enum options narrow as their parents change.
    /// Only used when <see cref="OptionsSource"/> is datasource.
    /// </summary>
    public string? OptionsFilterSql { get; set; }

    /// <summary>Enum parameters can allow several values (stored as a JSON array string).</summary>
    public bool Multiple { get; set; }

    public string? Description { get; set; }

    public int Version { get; set; }
    public int SchemaVersion { get; set; } = DefinitionSchema.CurrentVersion;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// Reusable database connection (MySQL / PostgreSQL / SQLite) shared by multiple datasources.
/// Datasources reference it by <see cref="DataSourceDefinition.ConnectionId"/>; the connection
/// details are resolved at read time so editing one profile updates every referencing source.
/// </summary>
public sealed class DatabaseConnection : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;
    public string? Folder { get; set; }

    /// <summary>Database provider type: mysql | postgres | sqlite (or another registered database provider).</summary>
    public string Type { get; set; } = "mysql";

    /// <summary>SQLite database file path (relative to data dir or absolute), other providers may leave empty.</summary>
    public string FilePath { get; set; } = "";

    /// <summary>ADO.NET connection string for MySQL / PostgreSQL (SQLite may also use one).</summary>
    public string? ConnectionString { get; set; }

    public string? Description { get; set; }
    public int Version { get; set; }
    public int SchemaVersion { get; set; } = DefinitionSchema.CurrentVersion;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    /// <summary>
    /// Shallow copy without the connection string, for API responses sent to callers that may not
    /// see credentials. The stored definition is never modified.
    /// </summary>
    public DatabaseConnection WithoutCredentials()
    {
        var copy = (DatabaseConnection)MemberwiseClone();
        copy.ConnectionString = null;
        return copy;
    }
}

public sealed class DataSourceDefinition : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;

    /// <summary>Folder inside the project; null / empty means 未分类.</summary>
    public string? Folder { get; set; }

    /// <summary>excel | sqlite | mysql | derived（derived = 以其它数据源为输入的 SQL）</summary>
    public string Type { get; set; } = "excel";

    /// <summary>Datasources this one reads from when <see cref="Type"/> is "derived".</summary>
    public List<string> SourceIds { get; set; } = new();

    /// <summary>Excel file path, or SQLite database path.</summary>
    public string FilePath { get; set; } = "";

    /// <summary>Additional Excel files merged into this source (same sheet / header / columns).</summary>
    public List<string> ExtraFiles { get; set; } = new();

    /// <summary>
    /// Optional client-side folder-import rule: comma/semicolon separated wildcard patterns matched
    /// against an Excel file name when choosing a folder (supports * and ?, {name} = datasource name).
    /// Only .xlsx / .xlsm files are considered; not used when reading stored files.
    /// </summary>
    public string? FilePattern { get; set; }

    /// <summary>When set, merged rows get a column with this name holding the source file name.</summary>
    public string? SourceFileNameColumn { get; set; }

    /// <summary>Optional shared database connection profile id. When set it overrides the inline connection fields.</summary>
    public string? ConnectionId { get; set; }

    /// <summary>ADO.NET connection string for MySQL. SQLite may also use one instead of <see cref="FilePath"/>.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Database table or view to read. Optional when <see cref="DbSql"/> is set.</summary>
    public string? Table { get; set; }

    /// <summary>Optional SELECT used to read the database source instead of <see cref="Table"/>.</summary>
    public string? DbSql { get; set; }

    /// <summary>Optional row limit applied when reading a database source.</summary>
    public int? MaxRows { get; set; }

    /// <summary>
    /// Optional GROUP BY columns pushed into the database query. Together with
    /// <see cref="Aggregates"/> this makes the source return summary rows instead of every detail row.
    /// </summary>
    public List<string> GroupBy { get; set; } = new();

    /// <summary>Aggregate columns for the pushed-down GROUP BY (empty = no pre-aggregation).</summary>
    public List<PreAggregateColumn> Aggregates { get; set; } = new();

    public string Sheet { get; set; } = "";
    public int HeaderRow { get; set; } = 1;
    public int HeaderRowCount { get; set; } = 1;
    public string? Range { get; set; }
    public int? DataStartRow { get; set; }
    public bool ForwardFillMerged { get; set; } = true;
    public bool SkipHiddenRows { get; set; } = true;
    public bool StopAtTotalRow { get; set; } = true;

    /// <summary>
    /// Text that marks a totals row (matched against the first four cells, equals or starts-with).
    /// Empty means the built-in keywords 合计 / 总计 / 小计.
    /// </summary>
    public List<string> TotalRowKeywords { get; set; } = new();

    /// <summary>What to do with a totals row found between data rows: stop (default) | skip.</summary>
    public string TotalRowAction { get; set; } = "stop";
    public Dictionary<string, string> TypeOverrides { get; set; } = new();

    /// <summary>
    /// The columns seen the last time the source was read (name + inferred type). Kept so the
    /// editor can show 列类型 / 显示 checkboxes without re-reading the workbook.
    /// </summary>
    public List<DataSourceColumn> Columns { get; set; } = new();

    public string? Description { get; set; }

    /// <summary>Optional: only keep these columns (in order). Empty means keep all.</summary>
    public List<string> SelectedColumns { get; set; } = new();

    /// <summary>Row filter conditions applied when loading.</summary>
    public List<FilterDefinition> Filters { get; set; } = new();

    /// <summary>Row-level security rules, applied according to the caller's role.</summary>
    public List<RowSecurityRule> RowSecurity { get; set; } = new();

    /// <summary>Optional SQL WHERE fragment applied after loading (DuckDB syntax), e.g. amount &gt; 100 AND status = 'OK'.</summary>
    public string? RowFilterSql { get; set; }

    /// <summary>
    /// Optional append-only incremental column for database Parquet extracts. The first access
    /// extracts all rows and records the maximum value; later accesses query only rows with a
    /// greater value and append a new Parquet part. Updates/deletes and duplicate watermark
    /// values are not detected; use a monotonically increasing id or timestamp.
    /// </summary>
    public string? IncrementalColumn { get; set; }

    /// <summary>
    /// Extra columns computed right after loading (before column selection / filters / SQL),
    /// e.g. <c>{"name":"登记日期","expression":"CAST(\"登记时间\" AS DATE)","format":"yyyy-MM-dd"}</c>.
    /// </summary>
    public List<ComputedColumn> ComputedColumns { get; set; } = new();

    /// <summary>If set, load the source then run this full SELECT (DuckDB) to produce the dataset.</summary>
    public string? CustomSql { get; set; }

    public int Version { get; set; }
    public int SchemaVersion { get; set; } = DefinitionSchema.CurrentVersion;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    /// <summary>Returns a shallow copy with connection fields taken from a shared profile.</summary>
    public DataSourceDefinition WithConnection(DatabaseConnection connection)
    {
        var copy = (DataSourceDefinition)MemberwiseClone();
        copy.Type = connection.Type;
        copy.FilePath = connection.FilePath ?? "";
        copy.ConnectionString = connection.ConnectionString;
        return copy;
    }

    /// <summary>
    /// Shallow copy without the connection string, for API responses sent to callers that may not
    /// see credentials. The stored definition is never modified.
    /// </summary>
    public DataSourceDefinition WithoutCredentials()
    {
        var copy = (DataSourceDefinition)MemberwiseClone();
        copy.ConnectionString = null;
        return copy;
    }

    /// <summary>The provider that reads this source (see <c>DataSourceProviders</c>).</summary>
    [JsonIgnore]
    public ReportStudio.Data.Providers.IDataSourceProvider? Provider =>
        ReportStudio.Data.Providers.DataSourceProviders.Find(Type);

    /// <summary>The SQL dialect of this source; ANSI for non-database sources.</summary>
    [JsonIgnore]
    public ReportStudio.Data.Providers.ISqlDialect Dialect =>
        ReportStudio.Data.Providers.DataSourceProviders.DialectFor(Type);

    [JsonIgnore]
    public bool IsSqlite => string.Equals(ReportStudio.Data.Providers.DataSourceProviders.Normalize(Type),
        "sqlite", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsMySql => string.Equals(ReportStudio.Data.Providers.DataSourceProviders.Normalize(Type),
        "mysql", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsPostgres => string.Equals(ReportStudio.Data.Providers.DataSourceProviders.Normalize(Type),
        "postgres", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsDatabase => ReportStudio.Data.Providers.DataSourceProviders.IsDatabase(Type);

    /// <summary>A derived source takes several datasources as input and runs <see cref="CustomSql"/> over them.</summary>
    [JsonIgnore]
    public bool IsDerived => string.Equals(Type, "derived", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A hand-written table: columns and rows typed in the UI (or the very same table produced by
    /// <see cref="CustomSql"/>). No file or database is involved.
    /// </summary>
    [JsonIgnore]
    public bool IsInline => string.Equals(Type, "inline", StringComparison.OrdinalIgnoreCase);

    /// <summary>Columns of a hand-written table, in display order.</summary>
    public List<InlineColumn> InlineColumns { get; set; } = new();

    /// <summary>Rows of a hand-written table; cells are text and converted per column type on read.</summary>
    public List<List<string?>> InlineRows { get; set; } = new();

    [JsonIgnore]
    public bool IsExcel => !IsDatabase && !IsDerived;

    /// <summary>Primary Excel file followed by any extra files, as configured (relative or absolute).</summary>
    [JsonIgnore]
    public IReadOnlyList<string> ExcelFiles
    {
        get
        {
            var files = new List<string>();
            if (!string.IsNullOrWhiteSpace(FilePath)) files.Add(FilePath.Trim());
            if (ExtraFiles is { Count: > 0 })
                files.AddRange(ExtraFiles.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()));
            return files;
        }
    }

    /// <summary>True when this source merges more than one Excel file.</summary>
    [JsonIgnore]
    public bool IsMerged => ExcelFiles.Count > 1;
}

/// <summary>
/// A totals row for a table: inserted after ordering and limiting, so it never competes with
/// the data rows. Cells are aggregated in DuckDB over the finished result.
/// </summary>
public sealed class TableSummaryRow
{
    /// <summary>bottom (default) or top.</summary>
    public string Position { get; set; } = "bottom";

    /// <summary>Text shown in the label column, e.g. 合计.</summary>
    public string Label { get; set; } = "合计";

    /// <summary>Column that shows <see cref="Label"/>; the first column when empty.</summary>
    public string? LabelColumn { get; set; }

    /// <summary>bold (default) or normal.</summary>
    public string? Style { get; set; } = "bold";

    /// <summary>Per-column totals; unlisted numeric columns default to SUM.</summary>
    public List<SummaryColumn> Columns { get; set; } = new();
}

/// <summary>One cell of a totals row.</summary>
public sealed class SummaryColumn
{
    /// <summary>Output column name.</summary>
    public string Name { get; set; } = "";

    /// <summary>sum | count | countdistinct | avg | min | max.</summary>
    public string? Agg { get; set; }

    /// <summary>SQL expression over the result columns, e.g. <c>sum("合格数") / sum("送检数")</c>.</summary>
    public string? Expression { get; set; }

    /// <summary>Fixed text for this cell.</summary>
    public string? Text { get; set; }
}

/// <summary>One column of a hand-written (inline) datasource.</summary>
public sealed class InlineColumn
{
    public string Name { get; set; } = "";

    /// <summary>Text | Number | Date | Bool.</summary>
    public string Type { get; set; } = "Text";

    /// <summary>Maps loose user input ("数字", "numeric", "date", ...) to a canonical type.</summary>
    public static string NormalizeType(string? type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        "number" or "numeric" or "数字" => "Number",
        "date" or "datetime" or "日期" => "Date",
        "time" or "时间" => "Time",
        "timestamp" or "datetime2" or "时间戳" => "Timestamp",
        "bool" or "boolean" or "布尔" => "Bool",
        _ => "Text"
    };
}

/// <summary>One computed column of a datasource: a SQL scalar expression evaluated per row.</summary>
public sealed class ComputedColumn
{
    /// <summary>Column name in the resulting dataset.</summary>
    public string Name { get; set; } = "";

    /// <summary>DuckDB scalar expression, e.g. <c>CAST("登记时间" AS DATE)</c>.</summary>
    public string Expression { get; set; } = "";

    /// <summary>Optional display format for the new column (Excel-style).</summary>
    public string? Format { get; set; }
}

public sealed class FilterDefinition
{
    public string Field { get; set; } = "";
    public string Operator { get; set; } = "=";
    public string Value { get; set; } = "";
}

/// <summary>
/// Conditional font colour configured on a table column (no template tag needed). Merged with the
/// <c>color:</c> / <c>rank:</c> clauses of a tag; the tag wins when both describe the same rule.
/// </summary>
public sealed class TableColorRule
{
    /// <summary>none | rank-top | rank-bottom | rank-both | above | below</summary>
    public string Preset { get; set; } = "none";

    /// <summary>How many rows a rank preset highlights.</summary>
    public int Count { get; set; } = 3;

    /// <summary>Threshold of the above / below presets.</summary>
    public double Value { get; set; }

    /// <summary>Primary colour (hex or a name such as red / green).</summary>
    public string Color { get; set; } = "FF0000";

    /// <summary>Colour of the opposite side for rank-both (top N red, bottom N green).</summary>
    public string SecondColor { get; set; } = "00B050";
}

/// <summary>One column of a <see cref="TableDefinition"/>.</summary>
public sealed class TableColumn
{
    public string Name { get; set; } = "";

    /// <summary>field | agg | expression</summary>
    public string Kind { get; set; } = "field";

    /// <summary>Source field for field/agg columns.</summary>
    public string? Field { get; set; }

    /// <summary>Aggregation for agg columns (sum, count, ...).</summary>
    public string? Agg { get; set; }

    /// <summary>Optional conditional colouring applied by the Word renderer.</summary>
    public TableColorRule? ColorRule { get; set; }

    /// <summary>Optional column width in pixels (dashboard table cards / HTML export).</summary>
    public int? Width { get; set; }

    /// <summary>Expression over other column names, e.g. [合格数] / [送检数].</summary>
    public string? Expression { get; set; }

    /// <summary>Optional condition applied to this aggregate column only (conditional count/sum).</summary>
    public List<FilterDefinition> Filters { get; set; } = new();

    public string? Format { get; set; }

    [JsonIgnore]
    public bool IsField => Kind.Equals("field", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsAgg => Kind.Equals("agg", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsExpression => Kind.Equals("expression", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One equality pair of a table join.</summary>
public sealed class JoinField
{
    /// <summary>Field on an already-joined source; may be written as "alias.field".</summary>
    public string Left { get; set; } = "";

    /// <summary>Field on the newly joined source; may be written as "alias.field".</summary>
    public string Right { get; set; } = "";
}

/// <summary>An extra datasource joined into a table.</summary>
public sealed class TableJoin
{
    public string SourceId { get; set; } = "";

    /// <summary>datasource | table — what <see cref="SourceId"/> points at.</summary>
    public string? Kind { get; set; }

    /// <summary>Table alias; defaults to the source ID.</summary>
    public string? Alias { get; set; }

    /// <summary>inner | left | right | full</summary>
    public string Type { get; set; } = "inner";

    public List<JoinField> On { get; set; } = new();
}

/// <summary>
/// A saved, tag-addressable table: a filtered detail list, a grouped aggregation,
/// a join of several datasources, or hand-written SQL. Rendered by {{#t:ID}}.
/// </summary>
public sealed class TableDefinition : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;

    /// <summary>Folder inside the project; null / empty means 未分类.</summary>
    public string? Folder { get; set; }

    public string SourceId { get; set; } = "";

    /// <summary>datasource | table — what <see cref="SourceId"/> points at.</summary>
    public string? SourceKind { get; set; }

    /// <summary>Optional totals row appended (or prepended) after the result is built.</summary>
    public TableSummaryRow? SummaryRow { get; set; }

    /// <summary>Extra sources joined to <see cref="SourceId"/> (datasources, or tables when the join kind is "table").</summary>
    public List<TableJoin> Joins { get; set; } = new();

    public string? GroupBy { get; set; }
    public List<TableColumn> Columns { get; set; } = new();
    public List<FilterDefinition> Filters { get; set; } = new();

    /// <summary>Hand-written SELECT; when set, the structured columns/group/filters are ignored.</summary>
    public string? Sql { get; set; }

    /// <summary>Datasources to load before running <see cref="Sql"/>.</summary>
    public List<string> SourceIds { get; set; } = new();

    /// <summary>Output column name (or source field) to sort by.</summary>
    public string? OrderBy { get; set; }

    public bool Descending { get; set; }
    public int? Limit { get; set; }
    public string? Description { get; set; }

    /// <summary>
    /// Default display format for numeric columns that do not set their own format.
    /// null/empty keeps <c>#,##0.##</c>; use <c>0.##</c> or <c>0</c> for no thousand separators.
    /// </summary>
    public string? NumberFormat { get; set; }

    public int Version { get; set; }
    public int SchemaVersion { get; set; } = DefinitionSchema.CurrentVersion;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    /// <summary>Snapshot comparison: null | prev | yoy | both.</summary>
    public string? CompareMode { get; set; }

    /// <summary>Column used to align rows with the snapshot table (defaults to the group field).</summary>
    public string? CompareKey { get; set; }

    /// <summary>Suffix appended to previous-period columns.</summary>
    public string CompareSuffix { get; set; } = "_上期";

    /// <summary>Suffix appended to last-year columns.</summary>
    public string CompareYoySuffix { get; set; } = "_同比";

    /// <summary>Append rows that only exist in the comparison snapshot.</summary>
    public bool CompareAppendMissing { get; set; } = true;

    [JsonIgnore]
    public bool IsSql => !string.IsNullOrWhiteSpace(Sql);

    [JsonIgnore]
    public bool IsGrouped => !IsSql && !string.IsNullOrWhiteSpace(GroupBy);
}

public sealed class MetricDefinition : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;

    /// <summary>Folder inside the project; null / empty means 未分类.</summary>
    public string? Folder { get; set; }

    public string? Description { get; set; }
    public string? SourceId { get; set; }
    public string? Agg { get; set; }
    public string? Field { get; set; }
    public string? GroupBy { get; set; }
    public string? OrderBy { get; set; }
    public bool Descending { get; set; }
    public string? Expression { get; set; }

    /// <summary>Hand-written SELECT returning one value, or two columns (category, value).</summary>
    public string? Sql { get; set; }

    /// <summary>Datasources to load before running <see cref="Sql"/>.</summary>
    public List<string> SourceIds { get; set; } = new();

    public List<FilterDefinition> Filters { get; set; } = new();
    public string Format { get; set; } = "";
    public string? Unit { get; set; }
    public int Version { get; set; }
    public int SchemaVersion { get; set; } = DefinitionSchema.CurrentVersion;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    [JsonIgnore]
    public bool IsSql => !string.IsNullOrWhiteSpace(Sql);

    [JsonIgnore]
    public bool IsSeries => !IsSql && !string.IsNullOrWhiteSpace(GroupBy);

    [JsonIgnore]
    public bool IsDerived => !IsSql && !string.IsNullOrWhiteSpace(Expression);
}

/// <summary>
/// A metric threshold alert: evaluate one scalar metric on a daily/weekly/monthly rhythm and
/// notify when it crosses the threshold. Reuses the schedule clock and the notification channels.
/// </summary>
public sealed class AlertDefinition : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;

    /// <summary>Folder inside the project; null / empty means 未分类.</summary>
    public string? Folder { get; set; }

    /// <summary>Scalar metric to watch.</summary>
    public string MetricId { get; set; } = "";

    /// <summary>
    /// Tenant-defined row-security role of the creator. Null = system identity (unrestricted).
    /// </summary>
    public string? RowSecurityRole { get; set; }

    /// <summary>&gt; | &gt;= | &lt; | &lt;= | = | !=</summary>
    public string Operator { get; set; } = ">";

    public double Threshold { get; set; }

    /// <summary>daily | weekly | monthly</summary>
    public string Frequency { get; set; } = "daily";

    public int DayOfWeek { get; set; } = 1;
    public int DayOfMonth { get; set; } = 1;

    /// <summary>Local time of day, HH:mm.</summary>
    public string Time { get; set; } = "08:30";

    /// <summary>none | current-day | previous-day | current-week | previous-week | current-month | previous-month</summary>
    public string PeriodMode { get; set; } = "none";

    public Dictionary<string, string> Params { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>none | prev | yoy — append the previous / last-year snapshot value to the message.</summary>
    public string CompareMode { get; set; } = "none";

    public List<string> Emails { get; set; } = new();
    public List<string> WeComWebhooks { get; set; } = new();

    /// <summary>Tenant notification subscription ids to notify in addition to the legacy fields.</summary>
    public List<string> SubscriptionIds { get; set; } = new();

    /// <summary>Notify only when the state changes (ok → firing, firing → ok) instead of every run.</summary>
    public bool NotifyOnChangeOnly { get; set; } = true;

    public bool Enabled { get; set; } = true;

    public DateTime? LastRunAt { get; set; }

    /// <summary>ok | firing | failed</summary>
    public string? LastStatus { get; set; }
    public double? LastValue { get; set; }
    public string? LastMessage { get; set; }
    public DateTime? LastNotifiedAt { get; set; }

    public int Version { get; set; }
    public int SchemaVersion { get; set; } = DefinitionSchema.CurrentVersion;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>A scheduled report: generate a template on a daily/weekly/monthly rhythm and push it out.</summary>
public sealed class ScheduleDefinition : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;

    /// <summary>Folder inside the project; null / empty means 未分类.</summary>
    public string? Folder { get; set; }

    public string TemplateId { get; set; } = "";

    /// <summary>
    /// Tenant-defined row-security role of the creator. Null = system identity (unrestricted).
    /// </summary>
    public string? RowSecurityRole { get; set; }

    public List<string> Formats { get; set; } = new() { "docx" };
    public Dictionary<string, string> Params { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? FileName { get; set; }

    /// <summary>daily | weekly | monthly</summary>
    public string Frequency { get; set; } = "weekly";

    /// <summary>1 = Monday … 7 = Sunday (weekly only).</summary>
    public int DayOfWeek { get; set; } = 1;

    /// <summary>1–31, clamped to the month length (monthly only).</summary>
    public int DayOfMonth { get; set; } = 1;

    /// <summary>Local time of day, HH:mm.</summary>
    public string Time { get; set; } = "08:30";

    /// <summary>none | current-day | previous-day | current-week | previous-week | current-month | previous-month</summary>
    public string PeriodMode { get; set; } = "none";

    public List<string> Emails { get; set; } = new();
    /// <summary>WeCom group-robot webhook URLs.</summary>
    public List<string> WeComWebhooks { get; set; } = new();

    /// <summary>Tenant notification subscription ids to notify in addition to the legacy fields.</summary>
    public List<string> SubscriptionIds { get; set; } = new();

    public bool Enabled { get; set; } = true;

    public DateTime? LastRunAt { get; set; }
    public string? LastStatus { get; set; }
    public string? LastMessage { get; set; }
    public string? LastJobId { get; set; }

    public int Version { get; set; }
    public int SchemaVersion { get; set; } = DefinitionSchema.CurrentVersion;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// A scheduled capture of a project's metric set into the metric snapshot history.
/// <see cref="MetricIds"/> empty means "all metrics in the project at run time".
/// </summary>
public sealed class MetricSnapshotSchedule : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;
    public string? Folder { get; set; }

    /// <summary>Explicit metric ids; empty = every metric in the project when the schedule runs.</summary>
    public List<string> MetricIds { get; set; } = new();

    /// <summary>daily | weekly | monthly</summary>
    public string Frequency { get; set; } = "daily";
    public int DayOfWeek { get; set; } = 1;
    public int DayOfMonth { get; set; } = 1;
    public string Time { get; set; } = "08:30";

    /// <summary>Row-security scope the schedule runs under; null = system / unrestricted.</summary>
    public string? RowSecurityRole { get; set; }

    public bool Enabled { get; set; } = true;
    public DateTime? LastRunAt { get; set; }
    /// <summary>ok | failed</summary>
    public string? LastStatus { get; set; }
    public string? LastMessage { get; set; }
    public string? LastSnapshotId { get; set; }

    public int Version { get; set; }
    public int SchemaVersion { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

public sealed class TemplateDefinition : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;

    /// <summary>Folder inside the project; null / empty means 未分类.</summary>
    public string? Folder { get; set; }

    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public string? Description { get; set; }
    public string Type { get; set; } = "docx"; // docx | html | pptx
    public DateTime UploadedAt { get; set; } = DateTime.Now;
    public int Version { get; set; }
    public int SchemaVersion { get; set; } = DefinitionSchema.CurrentVersion;

    /// <summary>Last metadata change (rename / re-project); <see cref="UploadedAt"/> is the original upload.</summary>
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

public sealed class TemplateTag
{
    public string Raw { get; set; } = "";
    public string Kind { get; set; } = "inline"; // inline | table | param | chart
    public string Name { get; set; } = "";
    public string? Dataset { get; set; }
    public string? Field { get; set; }
    public string? Format { get; set; }
    public string? Location { get; set; }
    public bool Resolved { get; set; }
}

public sealed class ChartInfo
{
    public string Part { get; set; } = "";
    public string? Title { get; set; }
    public string? Kind { get; set; }
    public List<string> Series { get; set; } = new();
    public bool HasEmbeddedWorkbook { get; set; }
}

public sealed class TemplateScanResult
{
    public List<TemplateTag> Tags { get; set; } = new();
    public List<string> Params { get; set; } = new();
    public List<string> Datasets { get; set; } = new();
    public List<string> Metrics { get; set; } = new();
    public List<ChartInfo> Charts { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

public sealed class MetricSeries
{
    public string Name { get; set; } = "";
    public List<string> Categories { get; set; } = new();
    public List<double> Values { get; set; } = new();
}

public sealed class MetricResult
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsSeries { get; set; }
    public object? Value { get; set; }
    public string Display { get; set; } = "";
    public MetricSeries? Series { get; set; }
}

public sealed class RenderRequest
{
    public string TemplateId { get; set; } = "";
    public Dictionary<string, string> Params { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? FileName { get; set; }
}

public sealed class RenderResult
{
    public string FileName { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public List<string> Warnings { get; set; } = new();
    public int MetricCount { get; set; }
    public long Size { get; set; }
}

public sealed class PreviewInfo
{
    public List<ColumnInfo> Columns { get; set; } = new();
    public List<object?[]> Rows { get; set; } = new();
    /// <summary>Total number of result rows, or null when the preview was truncated before the end.</summary>
    public int? TotalRows { get; set; }
    /// <summary>True when the source has more rows than the preview returned.</summary>
    public bool Truncated { get; set; }
    /// <summary>True when rows were read from the DuckDB extract cache instead of the source database.</summary>
    public bool FromCache { get; set; }
    /// <summary>When the cached extract was last written (only set when <see cref="FromCache"/> is true).</summary>
    public DateTime? CacheAt { get; set; }
    /// <summary>True when this database source can have a Parquet extract cache built for previews.</summary>
    public bool ExtractEligible { get; set; }
    /// <summary>True when a cached extract existed but was older than the configured TTL.</summary>
    public bool ExtractStale { get; set; }
    /// <summary>
    /// True when the preview saw at least <c>Preview:AutoBuildExtractMinRows</c> source rows, so a
    /// background extract build is worthwhile. The API only auto-enqueues when this is true.
    /// </summary>
    public bool ExtractLargeEnough { get; set; }
    public List<string> Warnings { get; set; } = new();
}

/// <summary>One column captured from the last read of a datasource.</summary>
public sealed class DataSourceColumn
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "Text";
}

/// <summary>
/// Row-level security for one datasource: a WHERE fragment applied only to the listed roles.
/// Empty <see cref="Roles"/> means "everyone"; a rule never applies when the caller has no role
/// (API-key / scheduled renders are system identities).
/// </summary>
public sealed class RowSecurityRule
{
    public string Name { get; set; } = "";

    /// <summary>WHERE fragment in DuckDB syntax, e.g. <c>"公司" = '浦东'</c>.</summary>
    public string Clause { get; set; } = "";

    /// <summary>Owner | Member; empty = all roles.</summary>
    public List<string> Roles { get; set; } = new();
}

/// <summary>One aggregate in a pushed-down GROUP BY, e.g. sum(数量) AS 数量合计.</summary>
public sealed class PreAggregateColumn
{
    /// <summary>count | sum | avg | min | max</summary>
    public string Function { get; set; } = "sum";

    /// <summary>Source column; empty means COUNT(*).</summary>
    public string Field { get; set; } = "";

    /// <summary>Output column name; empty falls back to field_function.</summary>
    public string Alias { get; set; } = "";
}

public sealed class ColumnInfo
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "Text";

    /// <summary>Optional display format for this column (tables can set it; datasources leave it null).</summary>
    public string? Format { get; set; }
}

public sealed class TableData
{
    public string Name { get; set; } = "";
    public List<ColumnInfo> Columns { get; set; } = new();
    public List<object?[]> Rows { get; set; } = new();
    public List<string> Warnings { get; set; } = new();

    /// <summary>Index of the totals row (first or last), or -1 when the table has none.</summary>
    public int SummaryRowIndex { get; set; } = -1;

    /// <summary>Whether the totals row is rendered bold.</summary>
    public bool SummaryRowBold { get; set; }

    public int IndexOf(string field) =>
        Columns.FindIndex(c => string.Equals(c.Name, field?.Trim(), StringComparison.OrdinalIgnoreCase));

    public object? Get(object?[] row, string field)
    {
        var i = IndexOf(field);
        return i >= 0 && i < row.Length ? row[i] : null;
    }
}

public sealed class WorkbookInfo
{
    public List<string> Sheets { get; set; } = new();
    public List<string> NamedRanges { get; set; } = new();
}
