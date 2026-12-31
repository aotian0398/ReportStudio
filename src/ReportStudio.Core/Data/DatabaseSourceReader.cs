using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using DuckDB.NET.Data;
using ReportStudio.Data.Providers;
using ReportStudio.Models;
using ColumnInfo = ReportStudio.Models.ColumnInfo;
using ReportStudio.Storage;

namespace ReportStudio.Data;

public sealed class DatabaseInspectResult
{
    public string Provider { get; set; } = "";
    public string? ServerVersion { get; set; }
    public List<string> Tables { get; set; } = new();
    public List<string> Columns { get; set; } = new();
}

/// <summary>
/// Reads MySQL / MariaDB / SQLite tables through their ADO.NET providers and
/// converts the result into the same <see cref="TableData"/> used by Excel sources.
/// </summary>
public sealed class DatabaseSourceReader
{
    private static readonly Regex SingleLikeParam = new(@"^'?\s*\{\{\s*p:[^}|]+?\s*\}\}\s*'?$", RegexOptions.Compiled);

    /// <summary>
    /// Process-wide default for <see cref="MaxRowsPerRead"/>, configured once by the web host.
    /// </summary>
    public static int DefaultMaxRowsPerRead { get; set; }

    /// <summary>
    /// Safety cap for reads that materialise rows in memory (0 = unlimited). Streaming Parquet
    /// extracts are not capped: they write straight to disk.
    /// </summary>
    public int MaxRowsPerRead { get; set; } = DefaultMaxRowsPerRead;

    /// <summary>Wraps the read SQL in the row cap unless the source already limits itself lower.</summary>
    private bool TryApplyReadCap(DataSourceDefinition source, ref string sql)
    {
        var cap = MaxRowsPerRead;
        if (cap <= 0) return false;
        if (source.MaxRows is > 0 && source.MaxRows.Value <= cap) return false;
        sql = DataSourceProviders.DialectFor(source.Type).ApplyLimit(sql, cap);
        return true;
    }

    private string CapWarning(DataSourceDefinition source) =>
        Localization.Loc.T("数据源「{0}」已达到读取行数上限 {1} 行；请用行筛选、预聚合或数据源的「读取行数上限」缩小范围。",
            source.Name, MaxRowsPerRead);

    private readonly IDataFileStore _files;
    private readonly List<IDataFileLease> _leases = new();

    private readonly ReportStore? _store;
    private readonly int _commandTimeoutSeconds;

    public DatabaseSourceReader(IDataFileStore files, ReportStore? store = null, int commandTimeoutSeconds = 60)
    {
        _files = files;
        _store = store;
        _commandTimeoutSeconds = commandTimeoutSeconds > 0 ? commandTimeoutSeconds : 60;
    }

    private DataSourceDefinition Resolve(DataSourceDefinition source) =>
        _store?.ResolveDataSource(source) ?? source;

    public TableData Read(DataSourceDefinition source, IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, string>? types = null, IReadOnlySet<string>? optional = null,
        IReadOnlyList<string>? rowSecurity = null)
    {
        source = Resolve(source);
        using var connection = CreateConnection(source);
        connection.Open();
        var sql = ResolveSql(source, parameters, types, optional, pushdown: true, rowSecurity);
        var capped = TryApplyReadCap(source, ref sql);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = _commandTimeoutSeconds;

        using var reader = command.ExecuteReader(CommandBehavior.SequentialAccess);
        var table = new TableData { Name = source.Name };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var name = MakeUnique(reader.GetName(i), seen);
            table.Columns.Add(new ColumnInfo { Name = name, Type = MapType(reader.GetFieldType(i)) });
        }

        while (reader.Read())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
                row[i] = ConvertValue(reader.IsDBNull(i) ? null : reader.GetValue(i), table.Columns[i].Type);
            table.Rows.Add(row);
        }

        if (table.Rows.Count == 0)
            table.Warnings.Add($"数据源「{source.Name}」的查询没有返回数据。");
        else if (capped && table.Rows.Count >= MaxRowsPerRead)
            table.Warnings.Add(CapWarning(source));
        return table;
    }

    /// <summary>
    /// Preview read: ask the source database for at most <paramref name="maxRows"/> rows
    /// (wrapped with the dialect's LIMIT) and stop reading once one extra row proves the result
    /// is truncated. Never materialises the whole result just to show a page.
    /// </summary>
    public async Task<(TableData Table, bool Truncated)> ReadLimitedAsync(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlyDictionary<string, string>? types,
        IReadOnlySet<string>? optional, IReadOnlyList<string>? rowSecurity, int maxRows,
        CancellationToken cancellationToken = default)
    {
        source = Resolve(source);
        maxRows = Math.Max(1, maxRows);
        using var connection = CreateConnection(source);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var sql = ResolveSql(source, parameters, types, optional, pushdown: true, rowSecurity);
        sql = DataSourceProviders.DialectFor(source.Type).ApplyLimit(sql, maxRows + 1);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = _commandTimeoutSeconds;
        using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken)
            .ConfigureAwait(false);

        var table = new TableData { Name = source.Name };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var name = MakeUnique(reader.GetName(i), seen);
            table.Columns.Add(new ColumnInfo { Name = name, Type = MapType(reader.GetFieldType(i)) });
        }

        var truncated = false;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (table.Rows.Count >= maxRows)
            {
                truncated = true;
                break;
            }
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
                row[i] = ConvertValue(reader.IsDBNull(i) ? null : reader.GetValue(i), table.Columns[i].Type);
            table.Rows.Add(row);
        }

        if (table.Rows.Count == 0 && !truncated)
            table.Warnings.Add($"数据源「{source.Name}」的查询没有返回数据。");
        return (table, truncated);
    }

    /// <summary>Schema-only read: returns the output columns without transferring any data rows.</summary>
    public List<ColumnInfo> ReadSchema(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, string>? types = null,
        IReadOnlySet<string>? optional = null,
        IReadOnlyList<string>? rowSecurity = null)
    {
        source = Resolve(source);
        using var connection = CreateConnection(source);
        connection.Open();
        var sourceSql = ResolveSql(source, parameters, types, optional, pushdown: true, rowSecurity);
        var wrapped = $"SELECT * FROM ({sourceSql}) AS __rs_columns LIMIT 0";
        try
        {
            return ReadSchemaColumns(connection, wrapped);
        }
        catch
        {
            // Some providers do not support wrapping CTEs.
            return ReadSchemaColumns(connection, sourceSql);
        }
    }

    private List<ColumnInfo> ReadSchemaColumns(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = _commandTimeoutSeconds;
        using var reader = command.ExecuteReader(CommandBehavior.SchemaOnly);
        var columns = new List<ColumnInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var name = MakeUnique(reader.GetName(i), seen);
            string type;
            try { type = MapType(reader.GetFieldType(i)); }
            catch { type = "Text"; }
            columns.Add(new ColumnInfo { Name = name, Type = type });
        }
        return columns;
    }

    /// <summary>
    /// Streams a query result into columnar batches (typed arrays + dictionary-encoded text)
    /// instead of materialising one object array per row. Used by table pushdown and callers
    /// that want a memory-bounded result.
    /// </summary>
    public ColumnarTable QueryColumnar(DataSourceDefinition source, string sql,
        IReadOnlyList<ColumnInfo>? schema = null, int batchSize = 65_536)
    {
        source = Resolve(source);
        using var connection = CreateConnection(source);
        connection.Open();
        var capped = TryApplyReadCap(source, ref sql);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = _commandTimeoutSeconds;
        using var reader = command.ExecuteReader(CommandBehavior.SequentialAccess);

        List<ColumnInfo> columns;
        if (schema is not null && schema.Count == reader.FieldCount)
        {
            columns = schema.Select(column => new ColumnInfo
            {
                Name = column.Name, Type = column.Type, Format = column.Format
            }).ToList();
        }
        else
        {
            columns = new List<ColumnInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                columns.Add(new ColumnInfo
                {
                    Name = MakeUnique(reader.GetName(i), seen),
                    Type = MapType(reader.GetFieldType(i))
                });
            }
        }

        var builder = new ColumnarTableBuilder(columns, batchSize);
        var row = new object?[columns.Count];
        while (reader.Read())
        {
            for (var i = 0; i < columns.Count; i++)
                row[i] = reader.IsDBNull(i) ? null : ConvertValue(reader.GetValue(i), columns[i].Type);
            builder.AddRow(row);
        }

        var result = builder.Build(source.Name);
        if (capped && result.RowCount >= MaxRowsPerRead) result.Warnings.Add(CapWarning(source));
        return result;
    }

    public DatabaseInspectResult Inspect(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        source = Resolve(source);
        using var connection = CreateConnection(source);
        connection.Open();

        var result = new DatabaseInspectResult
        {
            Provider = ProviderFor(source).Id,
            ServerVersion = SafeServerVersion(connection)
        };

        result.Tables = ListTables(connection, source);
        result.Columns = ListColumns(connection, source, parameters);
        return result;
    }

    public void Test(DataSourceDefinition source)
    {
        source = Resolve(source);
        using var connection = CreateConnection(source);
        connection.Open();
    }

    /// <summary>The database provider backing this definition.</summary>
    private static IDatabaseProvider ProviderFor(DataSourceDefinition source) =>
        DataSourceProviders.FindDatabase(source.Type)
        ?? throw new InvalidOperationException($"不支持的数据源类型：{source.Type}");

    private DbConnection CreateConnection(DataSourceDefinition source)
    {
        source = Resolve(source);
        var connection = ProviderFor(source).CreateConnection(source, LeaseFile);
        // A leased file (or downloaded temp copy) lives exactly as long as the connection.
        connection.Disposed += (_, _) => ReleaseLeases();
        return connection;
    }

    /// <summary>Leases a datasource file; released when the connection that uses it is disposed.</summary>
    private string LeaseFile(string reference)
    {
        var lease = _files.Lease(reference);
        _leases.Add(lease);
        return lease.Path;
    }

    private void ReleaseLeases()
    {
        foreach (var lease in _leases) lease.Dispose();
        _leases.Clear();
    }

    private static string ResolveSql(DataSourceDefinition source, IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, string>? types = null, IReadOnlySet<string>? optional = null,
        bool pushdown = false, IReadOnlyList<string>? rowSecurity = null, string? extraCondition = null)
    {
        var sql = ResolveBaseSql(source, parameters, types);
        GuardDatabaseSql(sql);

        // Filters and pre-aggregation are only pushed down on a real read (parameters known);
        // schema inspection must not depend on them.
        if (pushdown) sql = PushDown(source, sql, parameters, types, optional, rowSecurity, extraCondition);

        var limit = source.MaxRows is > 0 ? source.MaxRows : null;
        if (limit is null) return sql;

        // Wrap instead of appending, so user SQL that already has ORDER BY / LIMIT still works.
        return DataSourceProviders.DialectFor(source.Type).ApplyLimit(sql, limit.Value);
    }

    private static string ResolveBaseSql(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlyDictionary<string, string>? types)
    {
        if (!string.IsNullOrWhiteSpace(source.DbSql))
        {
            var sql = SqlGuard.Validate(source.DbSql!, $"数据源「{source.Name}」");
            return SqlText.Substitute(sql, parameters, types);
        }
        if (string.IsNullOrWhiteSpace(source.Table))
            throw new InvalidOperationException("请选择数据库表，或填写查询 SQL。");
        return $"SELECT * FROM {QuoteTable(source, source.Table!)}";
    }

    /// <summary>
    /// The exact SQL a normal read executes, including source filters, row security, optional
    /// pre-aggregation, parameter substitution and MaxRows. Used by table-engine pushdown.
    /// </summary>
    internal static string BuildReadSql(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, string>? types = null, IReadOnlySet<string>? optional = null,
        IReadOnlyList<string>? rowSecurity = null, string? extraCondition = null) =>
        ResolveSql(source, parameters, types, optional, pushdown: true, rowSecurity, extraCondition);

    /// <summary>
    /// True when every configured visual filter can be translated for this dialect. Post-read
    /// processing (computed columns, custom SQL, row filters, selected columns) is not considered.
    /// </summary>
    public static bool CanPushDownAllFilters(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, string>? types = null, IReadOnlySet<string>? optional = null)
    {
        var filters = source.Filters ?? new List<FilterDefinition>();
        if (filters.Count == 0) return true;
        var known = (source.Columns ?? new List<DataSourceColumn>())
            .Where(column => !string.IsNullOrWhiteSpace(column.Name))
            .GroupBy(column => column.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Type, StringComparer.OrdinalIgnoreCase);
        if (known.Count == 0) return false;

        var candidates = new HashSet<string>(optional ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        if (types is not null)
            foreach (var pair in types)
                if (string.Equals((pair.Value ?? "").Trim(), "enum", StringComparison.OrdinalIgnoreCase))
                    candidates.Add(pair.Key);
        var dropped = candidates
            .Where(name => SqlText.IsUnsetOrAll(name, parameters, types, optional))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var filter in filters)
        {
            var field = (filter.Field ?? "").Trim();
            if (field.Length == 0) continue;
            if (!known.TryGetValue(field, out var type)) return false;
            var raw = filter.Value ?? "";
            if (SqlText.References(raw).Any(name => dropped.Contains(name))) continue;
            var op = (filter.Operator ?? "=").Trim().ToLowerInvariant();
            switch (op)
            {
                case "isnull":
                case "notnull":
                case "=":
                case "!=":
                case "<>":
                case ">":
                case ">=":
                case "<":
                case "<=":
                    break;
                case "in":
                case "notin":
                    if (InCondition(QuoteIdent(source, field), op, raw) is null) return false;
                    break;
                case "contains":
                case "notcontains":
                case "startswith":
                    if (!string.Equals(type, "Text", StringComparison.OrdinalIgnoreCase)) return false;
                    if (!TryLikeValue(raw, parameters, types, out _)) return false;
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Streams the source query result straight into a temporary DuckDB database and writes a
    /// ZSTD-compressed Parquet file, without materialising rows in C#. The source result includes
    /// all pushed-down filters, row security, parameters and optional pre-aggregation; callers
    /// must ensure the datasource has no post-read processing.
    /// </summary>
    public (List<ColumnInfo> Columns, int RowCount) ExtractToParquet(DataSourceDefinition source, string outputPath,
        IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, string>? types = null, IReadOnlySet<string>? optional = null,
        IReadOnlyList<string>? rowSecurity = null, string? tempDirectory = null, string? extraCondition = null)
    {
        source = Resolve(source);
        using var connection = CreateConnection(source);
        connection.Open();
        var sql = ResolveSql(source, parameters, types, optional, pushdown: true, rowSecurity, extraCondition);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = _commandTimeoutSeconds;
        using var reader = command.ExecuteReader(CommandBehavior.SequentialAccess);

        var columns = new List<ColumnInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            columns.Add(new ColumnInfo
            {
                Name = MakeUnique(reader.GetName(i), seen),
                Type = MapType(reader.GetFieldType(i))
            });
        }

        var stageDirectory = string.IsNullOrWhiteSpace(tempDirectory)
            ? Path.GetDirectoryName(outputPath)!
            : tempDirectory;
        Directory.CreateDirectory(stageDirectory);
        var stagePath = Path.Combine(stageDirectory, $".extract-stage-{Guid.NewGuid():N}.duckdb");
        var rowCount = 0;
        try
        {
            using (var stage = new DuckDBConnection($"DataSource={stagePath}"))
            {
                stage.Open();
                Execute(stage, "SET TimeZone='UTC'");
                try { Execute(stage, $"SET temp_directory='{stageDirectory.Replace("'", "''").Replace("\\", "/")}'"); } catch { }
                var columnSql = string.Join(", ",
                    columns.Select(column => $"{DuckDbSession.Q(column.Name)} {DuckDbSession.SqlType(column.Type)}"));
                Execute(stage, $"CREATE TABLE __rs_extract ({columnSql})");

                using (var appender = stage.CreateAppender("__rs_extract"))
                {
                    while (reader.Read())
                    {
                        var row = appender.CreateRow();
                        for (var i = 0; i < columns.Count; i++)
                        {
                            if (reader.IsDBNull(i))
                            {
                                row.AppendNullValue();
                                continue;
                            }
                            var value = ConvertValue(reader.GetValue(i), columns[i].Type);
                            DuckDbSession.AppendValue(row, value, columns[i].Type);
                        }
                        row.EndRow();
                        rowCount++;
                    }
                }

                var escaped = outputPath.Replace("\\", "/").Replace("'", "''");
                Execute(stage, $"COPY __rs_extract TO '{escaped}' (FORMAT PARQUET, COMPRESSION ZSTD)");
            }
        }
        finally
        {
            if (File.Exists(stagePath)) TryDelete(stagePath);
            if (File.Exists(stagePath + ".wal")) TryDelete(stagePath + ".wal");
            if (Directory.Exists(stagePath + ".tmp")) Directory.Delete(stagePath + ".tmp", recursive: true);
        }
        return (columns, rowCount);
    }

    private static void Execute(DuckDBConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* temp cleanup is best effort */ }
    }

    /// <summary>
    /// Rewrites <c>SELECT * FROM t</c> (or the user's query) into a filtered / grouped query so the
    /// database does the work: <c>SELECT … FROM (base) WHERE … GROUP BY …</c>. The in-memory filter
    /// still runs afterwards as a safety net for conditions that cannot be translated.
    /// </summary>
    private static string PushDown(DataSourceDefinition source, string baseSql,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlyDictionary<string, string>? types,
        IReadOnlySet<string>? optional, IReadOnlyList<string>? rowSecurity = null,
        string? extraCondition = null)
    {
        var conditions = BuildFilterConditions(source, parameters, types, optional);
        if (rowSecurity is { Count: > 0 })
            conditions.AddRange(rowSecurity
                .Where(clause => !string.IsNullOrWhiteSpace(clause))
                .Select(clause => "(" + SqlText.Substitute(clause.Trim(), parameters, types).Trim() + ")"));
        if (!string.IsNullOrWhiteSpace(extraCondition))
            conditions.Add("(" + extraCondition.Trim() + ")");
        var grouped = BuildPreAggregate(source, out var groupBy);

        if (conditions.Count == 0 && grouped is null) return baseSql;

        var body = baseSql.Trim().TrimEnd(';');
        var sql = $"SELECT {grouped ?? "*"} FROM ({body}){DataSourceProviders.DialectFor(source.Type).TableAliasSeparator}__rs_src";
        if (conditions.Count > 0) sql += " WHERE " + string.Join(" AND ", conditions);
        if (groupBy.Count > 0) sql += " GROUP BY " + string.Join(", ", groupBy);
        return sql;
    }

    /// <summary>
    /// Translates the visual row filters into a SQL WHERE. Conditions that cannot be expressed
    /// safely across MySQL / PostgreSQL / SQLite are skipped and stay in the in-memory pass.
    /// </summary>
    private static List<string> BuildFilterConditions(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlyDictionary<string, string>? types,
        IReadOnlySet<string>? optional)
    {
        var conditions = new List<string>();
        var filters = source.Filters ?? new List<FilterDefinition>();
        if (filters.Count == 0) return conditions;

        // Without a column snapshot the field names cannot be verified; stay on the safe path.
        var known = (source.Columns ?? new List<DataSourceColumn>())
            .Where(column => !string.IsNullOrWhiteSpace(column.Name))
            .GroupBy(column => column.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Type, StringComparer.OrdinalIgnoreCase);
        if (known.Count == 0) return conditions;

        var candidates = new HashSet<string>(optional ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        if (types is not null)
            foreach (var pair in types)
                if (string.Equals((pair.Value ?? "").Trim(), "enum", StringComparison.OrdinalIgnoreCase))
                    candidates.Add(pair.Key);
        var dropped = candidates
            .Where(name => SqlText.IsUnsetOrAll(name, parameters, types, optional))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var filter in filters)
        {
            var field = (filter.Field ?? "").Trim();
            if (field.Length == 0 || !known.ContainsKey(field)) continue;

            var raw = filter.Value ?? "";
            // An optional parameter left empty means “全部”: drop the whole condition.
            if (SqlText.References(raw).Any(name => dropped.Contains(name))) continue;

            var column = QuoteIdent(source, field);
            var op = (filter.Operator ?? "=").Trim().ToLowerInvariant();
            string? condition = op switch
            {
                "isnull" => $"{column} IS NULL",
                "notnull" => $"{column} IS NOT NULL",
                "in" or "notin" => InCondition(column, op, raw),
                "contains" or "notcontains" or "startswith" =>
                    TryLikeValue(raw, parameters, types, out var likeValue)
                        ? LikeCondition(source, column, op, likeValue, known[field])
                        : null,
                "=" or "!=" or "<>" or ">" or ">=" or "<" or "<=" =>
                    $"{column} {NormalizeOperator(op)} {ValueSql(raw)}",
                _ => null
            };

            if (condition is null) continue;
            conditions.Add(SqlText.Substitute(condition, parameters, types).Trim());
        }

        return conditions;
    }

    /// <summary>
    /// The SQL a read would execute after filter / pre-aggregation pushdown. Exposed so the UI and
    /// tests can show exactly what the database is asked to do.
    /// </summary>
    public static string DescribePushDown(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, string>? types = null, IReadOnlySet<string>? optional = null,
        IReadOnlyList<string>? rowSecurity = null)
    {
        var baseSql = ResolveBaseSql(source, parameters, types);
        GuardDatabaseSql(baseSql);
        return PushDown(source, baseSql, parameters, types, optional, rowSecurity);
    }

    /// <summary>
    /// Runs an arbitrary (already validated) aggregate query against the source and returns the
    /// rows. Used by the metric push-down path so a big table never has to be materialised.
    /// </summary>
    public TableData Query(DataSourceDefinition source, string sql)
    {
        source = Resolve(source);
        using var connection = CreateConnection(source);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = _commandTimeoutSeconds;

        using var reader = command.ExecuteReader(CommandBehavior.SequentialAccess);
        var table = new TableData { Name = source.Name };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
            table.Columns.Add(new ColumnInfo
            {
                Name = MakeUnique(reader.GetName(i), seen),
                Type = MapType(reader.GetFieldType(i))
            });

        while (reader.Read())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
                row[i] = ConvertValue(reader.IsDBNull(i) ? null : reader.GetValue(i), table.Columns[i].Type);
            table.Rows.Add(row);
        }
        return table;
    }

    /// <summary>Builds the pushed-down "column &gt; watermark" condition for incremental extracts.</summary>
    public static string BuildIncrementalCondition(DataSourceDefinition source, string column, string type,
        string watermark)
    {
        var quoted = QuoteIdent(source, column);
        string literal;
        if (string.Equals(type, "Number", StringComparison.OrdinalIgnoreCase))
        {
            if (!double.TryParse(watermark, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ||
                double.IsNaN(number) || double.IsInfinity(number))
                throw new InvalidOperationException($"增量列「{column}」的水位不是有效数字：{watermark}");
            literal = number.ToString("R", CultureInfo.InvariantCulture);
        }
        else if (string.Equals(type, "Text", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(type, "Date", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(type, "Timestamp", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(type, "Time", StringComparison.OrdinalIgnoreCase))
        {
            literal = "'" + watermark.Replace("'", "''") + "'";
        }
        else
        {
            throw new InvalidOperationException($"增量列「{column}」的类型 {type} 不支持增量水位比较。");
        }
        return $"{quoted} > {literal}";
    }

    /// <summary>Formats a DuckDB max() result as a stable incremental watermark string.</summary>
    public static string? FormatIncrementalWatermark(object? value) => value switch
    {
        null or DBNull => null,
        DateTime date => date.TimeOfDay == TimeSpan.Zero
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : date.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        TimeSpan span => span.ToString("c", CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        float number => ((double)number).ToString("R", CultureInfo.InvariantCulture),
        decimal number => number.ToString("R", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)
    };

    private static string NormalizeOperator(string op) => op == "<>" ? "!=" : op;

    /// <summary>A filter value: keep a lone parameter placeholder so the typed literal is rendered.</summary>
    private static string ValueSql(string raw)
    {
        var text = raw.Trim();
        if (text.StartsWith("{{", StringComparison.Ordinal) && text.EndsWith("}}", StringComparison.Ordinal) &&
            SqlText.References(text).Count == 1)
            return text;
        return "'" + text.Replace("'", "''") + "'";
    }

    private static string? InCondition(string column, string op, string raw)
    {
        var text = raw.Trim();
        var negate = op == "notin" ? " NOT" : "";

        // Multi-select parameter: Literal() expands the JSON array into a literal list.
        if (text.StartsWith("{{", StringComparison.Ordinal) && text.EndsWith("}}", StringComparison.Ordinal) &&
            SqlText.References(text).Count == 1)
            return $"{column}{negate} IN ({text})";

        var values = text.Split(new[] { ',', '，', ';' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (values.Length == 0) return null;
        return $"{column}{negate} IN ({string.Join(", ", values.Select(value => "'" + value.Replace("'", "''") + "'"))})";
    }

    /// <summary>
    /// Resolves a LIKE filter value. A lone <c>{{p:name}}</c> placeholder is rendered to its typed
    /// literal and turned back into plain text so the dialect can build its LIKE pattern; values
    /// with mixed expressions or multi-value arrays stay in the in-memory pass.
    /// </summary>
    private static bool TryLikeValue(string raw, IReadOnlyDictionary<string, string>? parameters,
        IReadOnlyDictionary<string, string>? types, out string value)
    {
        value = "";
        var text = raw.Trim();
        if (text.Length == 0) return false;
        if (SqlText.References(text).Count == 0)
        {
            value = text;
            return true;
        }
        if (!SingleLikeParam.IsMatch(text)) return false;
        var rendered = SqlText.Substitute(text, parameters, types).Trim();
        if (rendered.Length == 0) return false;
        if (rendered.Length >= 2 && rendered[0] == '\'' && rendered[^1] == '\'')
        {
            value = rendered[1..^1].Replace("''", "'");
            return value.Length > 0;
        }
        // Numeric / boolean literal (e.g. a number parameter used on a text column).
        value = rendered;
        return value.Length > 0 && !value.Contains(',');
    }

    private static string? LikeCondition(DataSourceDefinition source, string column, string op, string raw,
        string type)
    {
        // LIKE is only meaningful on text.
        if (!string.Equals(type, "Text", StringComparison.OrdinalIgnoreCase)) return null;

        var value = raw.Trim().Replace("'", "''");
        if (value.Length == 0) return null;

        var mode = op switch
        {
            "contains" => LikeMode.Contains,
            "notcontains" => LikeMode.NotContains,
            _ => LikeMode.StartsWith
        };
        return DataSourceProviders.DialectFor(source.Type).LikeExpression(column, value, mode);
    }

    /// <summary>SELECT list + GROUP BY for the optional pre-aggregation.</summary>
    private static string? BuildPreAggregate(DataSourceDefinition source, out List<string> groupBy)
    {
        groupBy = new List<string>();
        var columns = source.GroupBy ?? new List<string>();
        var aggregates = (source.Aggregates ?? new List<PreAggregateColumn>())
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Function))
            .ToList();
        if (columns.Count == 0 || aggregates.Count == 0) return null;

        var known = (source.Columns ?? new List<DataSourceColumn>())
            .Select(column => column.Name?.Trim())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (known.Count == 0) return null;

        var parts = new List<string>();
        foreach (var name in columns)
        {
            var trimmed = (name ?? "").Trim();
            if (trimmed.Length == 0 || !known.Contains(trimmed)) continue;
            var quoted = QuoteIdent(source, trimmed);
            groupBy.Add(quoted);
            parts.Add(quoted);
        }

        foreach (var aggregate in aggregates)
        {
            var function = (aggregate.Function ?? "sum").Trim().ToLowerInvariant();
            if (function is not ("count" or "sum" or "avg" or "min" or "max")) continue;

            var field = (aggregate.Field ?? "").Trim();
            if (field.Length > 0 && !known.Contains(field)) continue;

            var target = field.Length == 0 ? "*" : QuoteIdent(source, field);
            var alias = string.IsNullOrWhiteSpace(aggregate.Alias)
                ? (field.Length == 0 ? "count" : $"{field}_{function}")
                : aggregate.Alias.Trim();
            parts.Add($"{function.ToUpperInvariant()}({target}) AS {QuoteIdent(source, alias)}");
        }

        if (groupBy.Count == 0 || parts.Count == groupBy.Count) return null;
        return string.Join(", ", parts);
    }

    private static string QuoteIdent(DataSourceDefinition source, string name) =>
        DataSourceProviders.DialectFor(source.Type).QuoteIdentifier(name);

    private static void GuardDatabaseSql(string sql)
    {
        var text = sql.ToLowerInvariant();
        if (text.Contains("into outfile") || text.Contains("into dumpfile") ||
            text.Contains("load_file(") || text.Contains("sleep(") || text.Contains("benchmark("))
            throw new InvalidOperationException("查询 SQL 包含不允许的数据库函数或写入操作。");
    }

    private static string QuoteTable(DataSourceDefinition source, string table) =>
        DataSourceProviders.DialectFor(source.Type).QuoteTable(table);

    private static List<string> ListTables(DbConnection connection, DataSourceDefinition source)
    {
        var sql = ProviderFor(source).Dialect.ListTablesSql;
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 30;
        using var reader = command.ExecuteReader();
        var tables = new List<string>();
        while (reader.Read())
            tables.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "");
        return tables.Where(t => t.Length > 0).ToList();
    }

    private List<string> ListColumns(DbConnection connection, DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        if (string.IsNullOrWhiteSpace(source.Table) && string.IsNullOrWhiteSpace(source.DbSql)) return new();
        var sourceSql = ResolveSql(source, parameters);
        var dialect = DataSourceProviders.DialectFor(source.Type);
        var sql = dialect.ApplyLimit($"SELECT * FROM ({sourceSql}){dialect.TableAliasSeparator}__rs_columns", 0);
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 30;
            using var reader = command.ExecuteReader(CommandBehavior.SchemaOnly);
            var columns = new List<string>();
            for (var i = 0; i < reader.FieldCount; i++) columns.Add(reader.GetName(i));
            return columns;
        }
        catch
        {
            // Some providers do not support wrapping CTEs. Fall back to schema-only
            // execution of the original query.
            using var command = connection.CreateCommand();
            command.CommandText = sourceSql;
            command.CommandTimeout = 30;
            using var reader = command.ExecuteReader(CommandBehavior.SchemaOnly);
            var columns = new List<string>();
            for (var i = 0; i < reader.FieldCount; i++) columns.Add(reader.GetName(i));
            return columns;
        }
    }

    private static string? SafeServerVersion(DbConnection connection)
    {
        try { return connection.ServerVersion; } catch { return null; }
    }

    private static string MakeUnique(string name, HashSet<string> seen)
    {
        var baseName = string.IsNullOrWhiteSpace(name) ? "column" : name.Trim();
        var candidate = baseName;
        var index = 1;
        while (!seen.Add(candidate)) candidate = $"{baseName}_{++index}";
        return candidate;
    }

    private static string MapType(Type? type)
    {
        if (type is null) return "Text";
        if (type == typeof(bool)) return "Bool";
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset) ||
            type == typeof(DateOnly) || type == typeof(TimeOnly)) return "Date";
        if (type == typeof(byte) || type == typeof(sbyte) ||
            type == typeof(short) || type == typeof(ushort) ||
            type == typeof(int) || type == typeof(uint) ||
            type == typeof(long) || type == typeof(ulong) ||
            type == typeof(float) || type == typeof(double) || type == typeof(decimal)) return "Number";
        return "Text";
    }

    internal static object? ConvertValue(object? value, string type)
    {
        if (value is null || value is DBNull) return null;
        try
        {
            return type switch
            {
                "Number" => Convert.ToDouble(value, CultureInfo.InvariantCulture),
                "Date" => value switch
                {
                    DateTime dt => dt,
                    DateTimeOffset dto => dto.DateTime,
                    DateOnly dateOnly => dateOnly.ToDateTime(TimeOnly.MinValue),
                    TimeOnly timeOnly => DateTime.Today.Add(timeOnly.ToTimeSpan()),
                    _ => Convert.ToDateTime(value, CultureInfo.InvariantCulture)
                },
                "Bool" => Convert.ToBoolean(value, CultureInfo.InvariantCulture),
                _ => value is byte[] bytes ? Convert.ToBase64String(bytes) : Convert.ToString(value, CultureInfo.InvariantCulture)
            };
        }
        catch
        {
            return type == "Text"
                ? Convert.ToString(value, CultureInfo.InvariantCulture)
                : null;
        }
    }
}
