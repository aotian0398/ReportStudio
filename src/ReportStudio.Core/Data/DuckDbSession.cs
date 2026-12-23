using System.Diagnostics;
using System.Globalization;
using System.Text;
using DuckDB.NET.Data;
using ReportStudio.Models;

namespace ReportStudio.Data;

/// <summary>One column of a query result.</summary>
public sealed record QueryColumn(string Name, string Type);

/// <summary>One in-memory DuckDB session per report render. Datasets are loaded as typed tables.</summary>
public sealed class DuckDbSession : IDisposable
{
    /// <summary>Internal source-order column. Never expose it to data source results.</summary>
    public const string RowColumn = "__row";

    private readonly DuckDBConnection _connection;
    private readonly Dictionary<string, string> _tables = new(StringComparer.OrdinalIgnoreCase);
    private bool _externalAccess;
    private int _seq;

    public DuckDbSession() : this(allowExternalAccess: false)
    {
    }

    /// <summary>
    /// Creates a session. Only trusted internal code may enable external access (for example
    /// to scan a persisted Parquet extract); user-supplied SQL must stay on the default,
    /// external-access-disabled session.
    /// </summary>
    internal DuckDbSession(bool allowExternalAccess, string? tempDirectory = null, int memoryLimitMb = 0)
    {
        _externalAccess = allowExternalAccess;
        _connection = new DuckDBConnection("DataSource=:memory:");
        _connection.Open();
        Execute("SET TimeZone='UTC'");
        if (!allowExternalAccess)
        {
            // User-supplied SQL runs in this session; keep DuckDB away from the filesystem.
            try { Execute("SET enable_external_access=false"); } catch { /* older DuckDB */ }
        }
        var effectiveMemory = memoryLimitMb > 0 ? memoryLimitMb : DuckDbRuntime.MemoryLimitMb;
        if (effectiveMemory > 0)
        {
            try { Execute($"SET memory_limit='{effectiveMemory}MB'"); } catch { /* older DuckDB */ }
        }
        var effectiveTemp = !string.IsNullOrWhiteSpace(tempDirectory) ? tempDirectory : DuckDbRuntime.TempDirectory;
        if (!string.IsNullOrWhiteSpace(effectiveTemp))
        {
            try
            {
                Directory.CreateDirectory(effectiveTemp);
                Execute($"SET temp_directory='{effectiveTemp.Replace("'", "''").Replace("\\", "/")}'");
            }
            catch { /* older DuckDB */ }
        }
    }

    /// <summary>
    /// Registers a trusted Parquet extract as a view. Only allowed on an internal session that
    /// was created with external access enabled; caller controls the path (it must come from
    /// the managed extract store, never from user SQL).
    /// </summary>
    public string EnsureParquetView(string key, string parquetPath)
    {
        if (!_externalAccess)
            throw new InvalidOperationException("当前会话不允许读取外部文件。");
        if (_tables.TryGetValue(key, out var existing)) return existing;
        var name = "ext_" + Sanitize(key) + "_" + (++_seq);
        var path = parquetPath.Replace('\\', '/').Replace("'", "''");
        Execute($"CREATE VIEW {Q(name)} AS SELECT *, ROW_NUMBER() OVER () AS {Q(RowColumn)} FROM read_parquet('{path}')");
        _tables[key] = name;
        if (!string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            Execute($"CREATE OR REPLACE VIEW {Q(key)} AS SELECT * FROM {Q(name)}");
        return name;
    }

    public string EnsureTable(string key, TableData table)
    {
        if (_tables.TryGetValue(key, out var existing)) return existing;

        var name = "ds_" + Sanitize(key) + "_" + (++_seq);
        var cols = new List<string> { $"{Q(RowColumn)} INTEGER" };
        foreach (var col in table.Columns)
            cols.Add($"{Q(col.Name)} {SqlType(col.Type)}");

        Execute($"CREATE TABLE {Q(name)} ({string.Join(", ", cols)})");

        using (var appender = _connection.CreateAppender(name))
        {
            var rowNo = 0;
            foreach (var row in table.Rows)
            {
                rowNo++;
                var appenderRow = appender.CreateRow();
                appenderRow.AppendValue(rowNo);
                for (var i = 0; i < table.Columns.Count; i++)
                {
                    var value = i < row.Length ? row[i] : null;
                    AppendValue(appenderRow, value, table.Columns[i].Type);
                }
                appenderRow.EndRow();
            }
        }

        _tables[key] = name;

        // Stable alias so hand-written SQL can refer to "ds_xxx" directly.
        if (!string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            Execute($"CREATE OR REPLACE VIEW {Q(key)} AS SELECT * FROM {Q(name)}");

        return name;
    }

    internal static void AppendValue(IDuckDBAppenderRow appender, object? value, string type)
    {
        if (value is null || value is DBNull)
        {
            appender.AppendNullValue();
            return;
        }
        switch (type)
        {
            case "Number":
                appender.AppendValue(Convert.ToDouble(value, CultureInfo.InvariantCulture));
                break;
            case "Date":
                appender.AppendValue(value switch
                {
                    DateTime dt => dt,
                    DateOnly date => date.ToDateTime(TimeOnly.MinValue),
                    _ => Convert.ToDateTime(value, CultureInfo.InvariantCulture)
                });
                break;
            case "Time":
                appender.AppendValue(value switch
                {
                    TimeSpan span => span,
                    DateTime moment => moment.TimeOfDay,
                    _ => TimeSpan.Parse(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0:0:0",
                        CultureInfo.InvariantCulture)
                });
                break;
            case "Timestamp":
                appender.AppendValue(value switch
                {
                    DateTime stamp => stamp,
                    DateOnly date => date.ToDateTime(TimeOnly.MinValue),
                    _ => Convert.ToDateTime(value, CultureInfo.InvariantCulture)
                });
                break;
            case "Bool":
                appender.AppendValue(Convert.ToBoolean(value, CultureInfo.InvariantCulture));
                break;
            default:
                appender.AppendValue(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
                break;
        }
    }

    /// <summary>
    /// Permanently disables external file access for this session. Used before running a
    /// user-authored CustomSql script after trusted Parquet reads are materialised into local
    /// DuckDB tables; file functions are rejected from that point on.
    /// </summary>
    public void DisableExternalAccess()
    {
        if (!_externalAccess) return;
        Execute("SET enable_external_access=false");
        _externalAccess = false;
    }

    private DuckDBCommand CreateCommand(string sql, object?[] args, out long queryId)
    {
        var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        try
        {
            if (DuckDbRuntime.QueryTimeoutSeconds > 0)
                cmd.CommandTimeout = DuckDbRuntime.QueryTimeoutSeconds;
        }
        catch { /* provider without timeout support */ }
        foreach (var arg in args)
        {
            var p = cmd.CreateParameter();
            p.Value = arg ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        queryId = DuckDbRuntime.RegisterCommand(cmd, sql);
        return cmd;
    }

    public object? Scalar(string sql, params object?[] args)
    {
        var watch = Stopwatch.StartNew();
        var rows = 0;
        long queryId = 0;
        Exception? error = null;
        try
        {
            using var cmd = CreateCommand(sql, args, out queryId);
            var value = cmd.ExecuteScalar();
            rows = 1;
            return value is DBNull ? null : value;
        }
        catch (Exception ex)
        {
            error = ex;
            throw;
        }
        finally
        {
            DuckDbRuntime.UnregisterQuery(queryId);
            DuckDbRuntime.Record(sql, watch, rows, error);
        }
    }

    public List<(string Category, double Value)> Series(string sql, params object?[] args)
    {
        var watch = Stopwatch.StartNew();
        var result = new List<(string, double)>();
        long queryId = 0;
        Exception? error = null;
        try
        {
            using var cmd = CreateCommand(sql, args, out queryId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var cat = reader.IsDBNull(0) ? "" : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "";
                var val = reader.IsDBNull(1) ? 0d : Convert.ToDouble(reader.GetValue(1), CultureInfo.InvariantCulture);
                result.Add((cat, val));
            }
            return result;
        }
        catch (Exception ex)
        {
            error = ex;
            throw;
        }
        finally
        {
            DuckDbRuntime.UnregisterQuery(queryId);
            DuckDbRuntime.Record(sql, watch, result.Count, error);
        }
    }

    /// <summary>Runs a statement that returns no result set (CREATE / DROP in a datasource script).</summary>
    public void ExecuteScript(string sql) => Execute(sql);

    /// <summary>Runs a query and returns raw rows (values converted to CLR types by the caller).</summary>
    public List<object?[]> Query(string sql, params object?[] args)
    {
        var result = Execute(sql, args);
        return result.Rows;
    }

    /// <summary>Runs a query and returns both the result schema and the rows (for hand-written SQL).</summary>
    public (List<QueryColumn> Columns, List<object?[]> Rows) Table(string sql, params object?[] args) =>
        Execute(sql, args);

    private (List<QueryColumn> Columns, List<object?[]> Rows) Execute(string sql, object?[] args)
    {
        var watch = Stopwatch.StartNew();
        var columns = new List<QueryColumn>();
        var rows = new List<object?[]>();
        long queryId = 0;
        Exception? error = null;
        try
        {
            using var cmd = CreateCommand(sql, args, out queryId);
            using var reader = cmd.ExecuteReader();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                string type;
                try { type = reader.GetDataTypeName(i); } catch { type = ""; }
                columns.Add(new QueryColumn(reader.GetName(i), AppType(type)));
            }
            while (reader.Read())
            {
                var row = new object?[reader.FieldCount];
                for (var i = 0; i < reader.FieldCount; i++)
                    row[i] = reader.IsDBNull(i) ? null : NormalizeValue(reader.GetValue(i));
                rows.Add(row);
            }
            return (columns, rows);
        }
        catch (Exception ex)
        {
            error = ex;
            throw;
        }
        finally
        {
            DuckDbRuntime.UnregisterQuery(queryId);
            DuckDbRuntime.Record(sql, watch, rows.Count, error);
        }
    }

    /// <summary>
    /// DuckDB returns DATE as <see cref="DateOnly"/> and TIME as <see cref="TimeOnly"/>, while
    /// the rest of the app (Excel, database sources, snapshots, appenders) works with
    /// <see cref="DateTime"/> / <see cref="TimeSpan"/>. Convert at the boundary so a value read
    /// from one query can be registered as a table again without surprises.
    /// </summary>
    private static object? NormalizeValue(object? value) => value switch
    {
        DateOnly date => date.ToDateTime(TimeOnly.MinValue),
        TimeOnly time => time.ToTimeSpan(),
        _ => value
    };

    private static string AppType(string databaseType) => databaseType.ToUpperInvariant() switch
    {
        "BOOLEAN" => "Bool",
        "TINYINT" or "SMALLINT" or "INTEGER" or "BIGINT" or "HUGEINT" or "UTINYINT" or "USMALLINT"
            or "UINTEGER" or "UBIGINT" or "FLOAT" or "REAL" or "DOUBLE" or "DECIMAL" => "Number",
        "TIME" => "Time",
        "DATE" or "TIMESTAMP" or "TIMESTAMP WITH TIME ZONE" or "TIMESTAMP_MS" or "TIMESTAMP_NS" or "TIMESTAMP_S" => "Date",
        _ when databaseType.Contains("DECIMAL", StringComparison.OrdinalIgnoreCase) => "Number",
        _ when databaseType.Contains("TIMESTAMP", StringComparison.OrdinalIgnoreCase) => "Date",
        _ => "Text"
    };

    private void Execute(string sql)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public static string Q(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    internal static string SqlType(string type) => type switch
    {
        "Number" => "DOUBLE",
        "Date" => "TIMESTAMP",
        "Time" => "TIME",
        "Timestamp" => "TIMESTAMP",
        "Bool" => "BOOLEAN",
        _ => "VARCHAR"
    };

    private static string Sanitize(string key)
    {
        var sb = new StringBuilder();
        foreach (var ch in key)
            sb.Append(char.IsLetterOrDigit(ch) && ch < 128 ? ch : '_');
        var s = sb.ToString().Trim('_');
        return string.IsNullOrEmpty(s) ? "t" : s;
    }

    public void Dispose() => _connection.Dispose();
}
