using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;
using ReportStudio.Models;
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
    private static readonly Regex IdentifierPart = new("^[A-Za-z_][A-Za-z0-9_$]*$", RegexOptions.Compiled);
    private readonly IDataFileStore _files;
    private readonly List<IDataFileLease> _leases = new();

    public DatabaseSourceReader(IDataFileStore files) => _files = files;

    public TableData Read(DataSourceDefinition source, IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, string>? types = null, IReadOnlySet<string>? optional = null)
    {
        using var connection = CreateConnection(source);
        connection.Open();
        var sql = ResolveSql(source, parameters, types, optional, pushdown: true);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 60;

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
        return table;
    }

    public DatabaseInspectResult Inspect(DataSourceDefinition source)
    {
        using var connection = CreateConnection(source);
        connection.Open();

        var result = new DatabaseInspectResult
        {
            Provider = source.IsSqlite ? "sqlite" : source.IsPostgres ? "postgres" : "mysql",
            ServerVersion = SafeServerVersion(connection)
        };

        result.Tables = ListTables(connection, source);
        result.Columns = ListColumns(connection, source);
        return result;
    }

    public void Test(DataSourceDefinition source)
    {
        using var connection = CreateConnection(source);
        connection.Open();
    }

    private DbConnection CreateConnection(DataSourceDefinition source)
    {
        if (source.IsSqlite)
        {
            var builder = new SqliteConnectionStringBuilder();
            if (!string.IsNullOrWhiteSpace(source.ConnectionString))
            {
                builder.ConnectionString = source.ConnectionString;
                if (!string.IsNullOrWhiteSpace(builder.DataSource) &&
                    builder.DataSource != ":memory:" &&
                    !Path.IsPathRooted(builder.DataSource))
                {
                    builder.DataSource = LeaseFile(builder.DataSource);
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(source.FilePath))
                    throw new InvalidOperationException("请填写 SQLite 数据库文件路径。");
                builder.DataSource = LeaseFile(source.FilePath);
                builder.Mode = SqliteOpenMode.ReadOnly;
            }
            var sqlite = new SqliteConnection(builder.ConnectionString);
            // The lease (and any downloaded temp copy) lives exactly as long as the connection.
            sqlite.Disposed += (_, _) => ReleaseLeases();
            return sqlite;
        }

        if (source.IsMySql)
        {
            if (string.IsNullOrWhiteSpace(source.ConnectionString))
                throw new InvalidOperationException("请填写 MySQL 连接字符串。");
            return new MySqlConnection(source.ConnectionString);
        }

        if (source.IsPostgres)
        {
            if (string.IsNullOrWhiteSpace(source.ConnectionString))
                throw new InvalidOperationException("请填写 PostgreSQL 连接字符串。");
            return new NpgsqlConnection(source.ConnectionString);
        }

        throw new InvalidOperationException($"不支持的数据源类型：{source.Type}");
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

    private string ResolveSql(DataSourceDefinition source, IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, string>? types = null, IReadOnlySet<string>? optional = null,
        bool pushdown = false)
    {
        string sql;
        if (!string.IsNullOrWhiteSpace(source.DbSql))
        {
            sql = SqlText.Substitute(SqlGuard.Validate(source.DbSql, $"数据源「{source.Name}」"), parameters, types);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(source.Table))
                throw new InvalidOperationException("请选择数据库表，或填写查询 SQL。");
            sql = $"SELECT * FROM {QuoteTable(source, source.Table!)}";
        }

        GuardDatabaseSql(sql);

        // Filters and pre-aggregation are only pushed down on a real read (parameters known);
        // schema inspection must not depend on them.
        if (pushdown) sql = PushDown(source, sql, parameters, types, optional);

        var limit = source.MaxRows is > 0 ? source.MaxRows : null;
        if (limit is null) return sql;

        // Wrap instead of appending, so user SQL that already has ORDER BY / LIMIT still works.
        return $"SELECT * FROM ({sql}) AS __rs_limited LIMIT {limit.Value}";
    }

    /// <summary>
    /// Rewrites <c>SELECT * FROM t</c> (or the user's query) into a filtered / grouped query so the
    /// database does the work: <c>SELECT … FROM (base) WHERE … GROUP BY …</c>. The in-memory filter
    /// still runs afterwards as a safety net for conditions that cannot be translated.
    /// </summary>
    private static string PushDown(DataSourceDefinition source, string baseSql,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlyDictionary<string, string>? types,
        IReadOnlySet<string>? optional)
    {
        var conditions = BuildFilterConditions(source, parameters, types, optional);
        var grouped = BuildPreAggregate(source, out var groupBy);

        if (conditions.Count == 0 && grouped is null) return baseSql;

        var body = baseSql.Trim().TrimEnd(';');
        var sql = $"SELECT {grouped ?? "*"} FROM ({body}) AS __rs_src";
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

        var dropped = (optional ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase))
            .Where(name => parameters is null ||
                           !parameters.TryGetValue(name, out var value) ||
                           SqlText.IsEmptyValue(value))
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
                    LikeCondition(column, op, raw, known[field]),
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
        IReadOnlyDictionary<string, string>? types = null, IReadOnlySet<string>? optional = null)
    {
        var baseSql = string.IsNullOrWhiteSpace(source.DbSql)
            ? $"SELECT * FROM {QuoteTable(source, source.Table ?? "t")}"
            : source.DbSql!;
        return PushDown(source, baseSql, parameters, types, optional);
    }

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

    private static string? LikeCondition(string column, string op, string raw, string type)
    {
        // LIKE is only meaningful on text, and a parameter placeholder would need dialect-specific
        // concatenation — both cases stay in the in-memory pass.
        if (!string.Equals(type, "Text", StringComparison.OrdinalIgnoreCase)) return null;
        if (SqlText.References(raw).Count > 0) return null;

        var value = raw.Trim().Replace("'", "''");
        if (value.Length == 0) return null;

        return op switch
        {
            "contains" => $"LOWER({column}) LIKE LOWER('%{value}%')",
            "notcontains" => $"LOWER({column}) NOT LIKE LOWER('%{value}%')",
            _ => $"LOWER({column}) LIKE LOWER('{value}%')"
        };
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
        source.IsMySql
            ? "`" + name.Replace("`", "``") + "`"
            : "\"" + name.Replace("\"", "\"\"") + "\"";

    private static void GuardDatabaseSql(string sql)
    {
        var text = sql.ToLowerInvariant();
        if (text.Contains("into outfile") || text.Contains("into dumpfile") ||
            text.Contains("load_file(") || text.Contains("sleep(") || text.Contains("benchmark("))
            throw new InvalidOperationException("查询 SQL 包含不允许的数据库函数或写入操作。");
    }

    private static string QuoteTable(DataSourceDefinition source, string table)
    {
        var parts = table.Split('.', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > 2 || parts.Any(p => !IdentifierPart.IsMatch(p)))
            throw new InvalidOperationException(
                $"表名「{table}」包含不支持的字符，请只填写表名（可带 schema），或改用查询 SQL。");

        var quote = source.IsMySql ? '`' : '"';
        return string.Join(".", parts.Select(part =>
            quote + part.Replace(quote.ToString(), new string(quote, 2)) + quote));
    }

    private static List<string> ListTables(DbConnection connection, DataSourceDefinition source)
    {
        var sql = source.IsSqlite
            ? "SELECT name FROM sqlite_master WHERE type IN ('table','view') AND name NOT LIKE 'sqlite_%' ORDER BY name"
            : source.IsPostgres
                ? "SELECT table_name FROM information_schema.tables " +
                  "WHERE table_schema = 'public' AND table_type IN ('BASE TABLE','VIEW') ORDER BY table_name"
                : "SHOW TABLES";
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 30;
        using var reader = command.ExecuteReader();
        var tables = new List<string>();
        while (reader.Read())
            tables.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "");
        return tables.Where(t => t.Length > 0).ToList();
    }

    private List<string> ListColumns(DbConnection connection, DataSourceDefinition source)
    {
        if (string.IsNullOrWhiteSpace(source.Table) && string.IsNullOrWhiteSpace(source.DbSql)) return new();
        var sourceSql = ResolveSql(source);
        var sql = $"SELECT * FROM ({sourceSql}) AS __rs_columns LIMIT 0";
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

    private static object? ConvertValue(object? value, string type)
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
