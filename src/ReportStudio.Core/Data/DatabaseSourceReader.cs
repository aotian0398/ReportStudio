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
        IReadOnlyDictionary<string, string>? types = null)
    {
        using var connection = CreateConnection(source);
        connection.Open();
        var sql = ResolveSql(source, parameters, types);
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
        IReadOnlyDictionary<string, string>? types = null)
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

        var limit = source.MaxRows is > 0 ? source.MaxRows : null;
        if (limit is null) return sql;

        // Wrap instead of appending, so user SQL that already has ORDER BY / LIMIT still works.
        return $"SELECT * FROM ({sql}) AS __rs_limited LIMIT {limit.Value}";
    }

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
