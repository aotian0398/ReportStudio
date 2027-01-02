using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReportStudio.Agent;
using ReportStudio.Data;
using ReportStudio.Data.Providers;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.BiAgent;

/// <summary>
/// What the read-only database exploration tools need from a host: the definition store, the
/// datasource input-file store and a connection lookup. Implemented by the local file workspace
/// and by the enterprise tenant scope.
/// </summary>
public interface IBiDatabaseWorkspace
{
    ReportStore Store { get; }
    IDataFileStore Files { get; }
    DatabaseConnection FindConnection(string? key);
}

public sealed class RawColumn
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "Text";
}

public sealed class RawTable
{
    public List<RawColumn> Columns { get; } = new();
    public List<object?[]> Rows { get; } = new();
    public bool Truncated { get; set; }
}

/// <summary>
/// Read-only raw database access for agent-driven exploration. Every query goes through
/// <see cref="SqlGuard.Validate"/> (single SELECT/WITH statement) and, where the provider supports
/// it, a read-only session (SQLite PRAGMA query_only, PostgreSQL / MySQL read-only transactions).
/// Results are row-capped so a model can never pull an unbounded table into context.
/// </summary>
public static class RawDatabase
{
    private static readonly Regex TableName = new(@"^[\p{L}\p{N}_$ .#-]+$", RegexOptions.Compiled);

    public static DataSourceDefinition Source(ReportStore store, DatabaseConnection connection, string? table = null,
        string? sql = null) =>
        store.ResolveDataSource(new DataSourceDefinition
        {
            Id = "_probe",
            Name = connection.Name,
            Type = connection.Type,
            ConnectionId = connection.Id,
            Table = table,
            DbSql = sql
        });

    public static string QuoteTable(DatabaseConnection connection, string? table)
    {
        var text = (table ?? "").Trim();
        if (text.Length == 0) throw new InvalidOperationException("请提供表名。");
        if (text.Length > 200 || !TableName.IsMatch(text) || text.Contains("--") || text.Contains("/*"))
            throw new InvalidOperationException($"表名「{text}」包含不支持的字符，请使用 db_list_tables 返回的表名（可以带 schema，如 dbo.sales）。");
        return DataSourceProviders.DialectFor(connection.Type).QuoteTable(text);
    }

    public static async Task<RawTable> ReadAsync(ReportStore store, IDataFileStore files, DatabaseConnection connection,
        string sql, int limit, int timeoutSeconds, CancellationToken cancellationToken = default)
    {
        var source = Source(store, connection, sql: sql);
        var provider = DataSourceProviders.FindDatabase(source.Type)
                       ?? throw new InvalidOperationException($"不支持的数据库类型：{source.Type}");
        var leases = new List<IDataFileLease>();
        string LeaseFile(string reference)
        {
            var lease = files.Lease(reference);
            leases.Add(lease);
            return lease.Path;
        }

        var seconds = Math.Clamp(timeoutSeconds, 5, 120);
        try
        {
            await using var db = provider.CreateConnection(source, LeaseFile);
            await db.OpenAsync(cancellationToken);

            var readOnly = ReadOnlyCommand(provider.Id);
            if (readOnly is not null)
            {
                try
                {
                    await using var ro = db.CreateCommand();
                    ro.CommandText = readOnly;
                    ro.CommandTimeout = 10;
                    await ro.ExecuteNonQueryAsync(cancellationToken);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // Older servers may reject the session setting; SqlGuard still blocks writes.
                }
            }

            await using var command = db.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = seconds;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds + 5));
            try
            {
                await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, timeout.Token);
                var table = new RawTable();
                var count = reader.FieldCount;
                for (var i = 0; i < count; i++)
                {
                    var type = "Text";
                    try { type = MapType(reader.GetFieldType(i)); } catch { /* provider may not expose a field type */ }
                    table.Columns.Add(new RawColumn { Name = reader.GetName(i), Type = type });
                }
                while (await reader.ReadAsync(timeout.Token))
                {
                    if (table.Rows.Count >= limit)
                    {
                        table.Truncated = true;
                        break;
                    }
                    var row = new object?[count];
                    for (var i = 0; i < count; i++)
                        row[i] = reader.IsDBNull(i) ? null : NormalizeValue(reader.GetValue(i));
                    table.Rows.Add(row);
                }
                return table;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException($"查询超时（{seconds} 秒）。请缩小查询范围或加过滤条件。");
            }
        }
        finally
        {
            foreach (var lease in leases)
            {
                try { lease.Dispose(); } catch { /* best effort */ }
            }
        }
    }

    public static async Task<string?> TestAsync(ReportStore store, IDataFileStore files, DatabaseConnection connection,
        CancellationToken cancellationToken = default)
    {
        var source = Source(store, connection);
        var provider = DataSourceProviders.FindDatabase(source.Type)
                       ?? throw new InvalidOperationException($"不支持的数据库类型：{source.Type}");
        var leases = new List<IDataFileLease>();
        string LeaseFile(string reference)
        {
            var lease = files.Lease(reference);
            leases.Add(lease);
            return lease.Path;
        }
        try
        {
            await using var db = provider.CreateConnection(source, LeaseFile);
            await db.OpenAsync(cancellationToken);
            try { return db.ServerVersion; } catch { return null; }
        }
        finally
        {
            foreach (var lease in leases)
            {
                try { lease.Dispose(); } catch { /* best effort */ }
            }
        }
    }

    private static string? ReadOnlyCommand(string providerId) => providerId switch
    {
        "sqlite" => "PRAGMA query_only = ON",
        "postgres" or "postgresql" or "kingbase" => "SET SESSION CHARACTERISTICS AS TRANSACTION READ ONLY",
        "mysql" or "mariadb" or "oceanbase" or "doris" or "starrocks" => "SET SESSION TRANSACTION READ ONLY",
        _ => null
    };

    private static string MapType(Type? type)
    {
        if (type is null) return "Text";
        if (type == typeof(bool)) return "Bool";
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly))
            return "Date";
        if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
            type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ||
            type == typeof(float) || type == typeof(double) || type == typeof(decimal))
            return "Number";
        if (type == typeof(byte[])) return "Binary";
        return "Text";
    }

    private static object? NormalizeValue(object? value) => value switch
    {
        null or DBNull => null,
        DateTime date => date.TimeOfDay == TimeSpan.Zero
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateTimeOffset date => date.ToString("yyyy-MM-dd HH:mm:sszzz", CultureInfo.InvariantCulture),
        byte[] bytes => $"<binary {bytes.Length} bytes>",
        Guid guid => guid.ToString(),
        TimeSpan span => span.ToString(),
        _ => value
    };
}

/// <summary>Tools that let the agent explore registered databases and register datasources.</summary>
public static class DatabaseTools
{
    public static IReadOnlyList<AgentTool> Create(IBiDatabaseWorkspace workspace) => new List<AgentTool>
    {
        new()
        {
            Name = "db_list_tables",
            Title = "列出数据库表",
            Description = "List the tables and views of a registered database connection (SQLite / MySQL / PostgreSQL / SQL Server / ClickHouse ...). Call this first when exploring a database. Optionally filter names with `search`. Connection credentials are never returned.",
            ParametersJson = """
            {"type":"object","properties":{
              "connection":{"type":"string","description":"Database connection id or exact name."},
              "search":{"type":"string","description":"Optional case-insensitive substring filter on table names."}
            },"required":["connection"]}
            """,
            Execute = (args, _) => Task.FromResult(ListTables(workspace, args))
        },
        new()
        {
            Name = "db_describe_table",
            Title = "查看表结构",
            Description = "Describe one database table or view: column names, inferred types (Text / Number / Date / Bool) and the row count when it can be computed quickly. Use it before writing metrics, tables or SQL against that table.",
            ParametersJson = """
            {"type":"object","properties":{
              "connection":{"type":"string","description":"Database connection id or exact name."},
              "table":{"type":"string","description":"Table or view name (optionally schema-qualified, e.g. dbo.sales)."}
            },"required":["connection","table"]}
            """,
            Execute = (args, ct) => DescribeTable(workspace, args, ct)
        },
        new()
        {
            Name = "db_sample_rows",
            Title = "抽样查看数据",
            Description = "Read a small sample (default 10, max 20 rows) from a database table or view to understand real values, formats, categories and date ranges. Uses a read-only connection and never returns more than `limit` rows. Prefer db_query with aggregates for larger analysis.",
            ParametersJson = """
            {"type":"object","properties":{
              "connection":{"type":"string","description":"Database connection id or exact name."},
              "table":{"type":"string","description":"Table or view name (optionally schema-qualified)."},
              "limit":{"type":"integer","description":"Rows to return, 1-20 (default 10)."}
            },"required":["connection","table"]}
            """,
            Execute = (args, ct) => SampleRows(workspace, args, ct)
        },
        new()
        {
            Name = "db_query",
            Title = "执行只读查询",
            Description = "Run one read-only SELECT / WITH query directly against a registered database (in that database's SQL dialect: use its quoting, date syntax and functions). Only a single SELECT/WITH statement is allowed; no DML/DDL, no semicolons, no shell. Rows are capped by `limit` (default 50, max 200) and results are truncated to fit the tool budget. Ideal for profiling: COUNT/SUM/AVG, MIN/MAX dates, DISTINCT values, GROUP BY distributions. Never guess column names: describe the table first.",
            ParametersJson = """
            {"type":"object","properties":{
              "connection":{"type":"string","description":"Database connection id or exact name."},
              "sql":{"type":"string","description":"One SELECT or WITH query in the database's own SQL dialect."},
              "limit":{"type":"integer","description":"Maximum rows to return, 1-200 (default 50)."}
            },"required":["connection","sql"]}
            """,
            Execute = (args, ct) => Query(workspace, args, ct)
        },
        new()
        {
            Name = "add_datasource",
            Title = "注册数据源",
            Description = "Save a ReportStudio datasource that reads from a registered database connection (a table/view via `table`, or a custom SELECT via `sql`). Returns the datasource id and columns. After this you can reference the datasource in metric/table definitions (`sourceId`) and in run_query (`FROM \"<id>\"`). Prefer a small, focused datasource per fact table or SELECT that you actually need.",
            ParametersJson = """
            {"type":"object","properties":{
              "connection":{"type":"string","description":"Database connection id or exact name."},
              "table":{"type":"string","description":"Table or view name to read (use either table or sql)."},
              "sql":{"type":"string","description":"Optional SELECT used to read the datasource instead of a table."},
              "id":{"type":"string","description":"Optional datasource id (letters, digits, underscore, dash; max 64). Generated when omitted."},
              "name":{"type":"string","description":"Display name."},
              "project":{"type":"string","description":"Optional project name; defaults to the default project."},
              "description":{"type":"string","description":"Optional description."}
            },"required":["connection"]}
            """,
            Execute = (args, ct) => AddDatasource(workspace, args, ct)
        }
    };

    private static AgentToolResult ListTables(IBiDatabaseWorkspace workspace, JsonElement args)
    {
        try
        {
            var connection = workspace.FindConnection(ToolJson.Str(args, "connection"));
            var reader = new DatabaseSourceReader(workspace.Files, workspace.Store, 30);
            var inspected = reader.Inspect(RawDatabase.Source(workspace.Store, connection));
            var tables = inspected.Tables
                .Where(name => !name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var search = (ToolJson.Str(args, "search") ?? "").Trim();
            if (search.Length > 0)
                tables = tables.Where(name => name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
            var total = tables.Count;
            var shown = tables.Take(500).ToList();
            return ToolJson.Ok(new
            {
                connection = connection.Id,
                type = connection.Type,
                total,
                tables = shown,
                truncated = total > shown.Count,
                note = shown.Count == 0
                    ? "没有找到表。请确认连接配置、schema 或权限。"
                    : "Use db_describe_table to inspect columns, db_sample_rows to see sample values and db_query for aggregates."
            }, $"列出 {connection.Name} 的 {total} 张表");
        }
        catch (Exception ex)
        {
            return ToolJson.Error(ex.Message);
        }
    }

    private static async Task<AgentToolResult> DescribeTable(IBiDatabaseWorkspace workspace, JsonElement args, CancellationToken ct)
    {
        try
        {
            var connection = workspace.FindConnection(ToolJson.Str(args, "connection"));
            var table = (ToolJson.Str(args, "table") ?? "").Trim();
            var quoted = RawDatabase.QuoteTable(connection, table);
            var sample = await RawDatabase.ReadAsync(workspace.Store, workspace.Files, connection,
                $"SELECT * FROM {quoted}", 1, 30, ct);
            long? rowCount = null;
            string? note = null;
            try
            {
                var count = await RawDatabase.ReadAsync(workspace.Store, workspace.Files, connection,
                    $"SELECT COUNT(*) AS row_count FROM {quoted}", 1, 20, ct);
                if (count.Rows.Count > 0 && count.Rows[0].Length > 0 && count.Rows[0][0] is not null)
                    rowCount = Convert.ToInt64(count.Rows[0][0], CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                note = "行数统计未完成：" + ex.Message;
            }
            return ToolJson.Ok(new
            {
                connection = connection.Id,
                table,
                columns = sample.Columns.Select(column => new { name = column.Name, type = column.Type }),
                rowCount,
                note
            }, $"表 {table}：{sample.Columns.Count} 列" + (rowCount is null ? "" : $"，{rowCount} 行"));
        }
        catch (Exception ex)
        {
            return ToolJson.Error(ex.Message);
        }
    }

    private static async Task<AgentToolResult> SampleRows(IBiDatabaseWorkspace workspace, JsonElement args, CancellationToken ct)
    {
        try
        {
            var connection = workspace.FindConnection(ToolJson.Str(args, "connection"));
            var table = (ToolJson.Str(args, "table") ?? "").Trim();
            var quoted = RawDatabase.QuoteTable(connection, table);
            var limit = Math.Clamp(ToolJson.Int(args, "limit") ?? 10, 1, 20);
            var result = await RawDatabase.ReadAsync(workspace.Store, workspace.Files, connection,
                $"SELECT * FROM {quoted}", limit, 30, ct);
            return ToolJson.Ok(new
            {
                connection = connection.Id,
                table,
                columns = result.Columns.Select(column => column.Name),
                rows = result.Rows,
                rowCount = result.Rows.Count,
                truncated = result.Truncated
            }, $"抽样 {table}：{result.Rows.Count} 行");
        }
        catch (Exception ex)
        {
            return ToolJson.Error(ex.Message);
        }
    }

    private static async Task<AgentToolResult> Query(IBiDatabaseWorkspace workspace, JsonElement args, CancellationToken ct)
    {
        try
        {
            var connection = workspace.FindConnection(ToolJson.Str(args, "connection"));
            var raw = ToolJson.Str(args, "sql");
            var sql = SqlGuard.Validate(raw, "db_query");
            var limit = Math.Clamp(ToolJson.Int(args, "limit") ?? 50, 1, 200);
            var result = await RawDatabase.ReadAsync(workspace.Store, workspace.Files, connection, sql, limit, 30, ct);
            var payload = new
            {
                connection = connection.Id,
                columns = result.Columns.Select(column => new { name = column.Name, type = column.Type }),
                rows = result.Rows,
                rowCount = result.Rows.Count,
                truncated = result.Truncated
            };
            var json = ToolJson.ToJson(payload);
            if (json.Length > 16_000)
            {
                // Drop trailing rows so the model still receives valid JSON.
                var rows = result.Rows.ToList();
                while (rows.Count > 1 && ToolJson.ToJson(new
                       {
                           connection = connection.Id,
                           columns = result.Columns.Select(column => new { name = column.Name, type = column.Type }),
                           rows,
                           rowCount = rows.Count,
                           truncated = true
                       }).Length > 16_000)
                    rows.RemoveAt(rows.Count - 1);
                json = ToolJson.ToJson(new
                {
                    connection = connection.Id,
                    columns = result.Columns.Select(column => new { name = column.Name, type = column.Type }),
                    rows,
                    rowCount = rows.Count,
                    truncated = true
                });
            }
            return new AgentToolResult
            {
                Ok = true,
                Content = json,
                Summary = $"查询 {connection.Name}：{result.Rows.Count} 行" + (result.Truncated ? "（已截断）" : "")
            };
        }
        catch (Exception ex)
        {
            return ToolJson.Error(ex.Message);
        }
    }

    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);

    private static async Task<AgentToolResult> AddDatasource(IBiDatabaseWorkspace workspace, JsonElement args, CancellationToken ct)
    {
        try
        {
            var connection = workspace.FindConnection(ToolJson.Str(args, "connection"));
            var table = (ToolJson.Str(args, "table") ?? "").Trim();
            var rawSql = (ToolJson.Str(args, "sql") ?? "").Trim();
            if (table.Length == 0 && rawSql.Length == 0)
                return ToolJson.Error("请提供 table 或 sql 之一。");
            if (table.Length > 0 && rawSql.Length > 0)
                return ToolJson.Error("table 与 sql 只能二选一。");

            string? validatedSql = null;
            string readSql;
            if (rawSql.Length > 0)
            {
                validatedSql = SqlGuard.Validate(rawSql, "add_datasource");
                readSql = validatedSql;
            }
            else
            {
                readSql = $"SELECT * FROM {RawDatabase.QuoteTable(connection, table)}";
            }

            var sample = await RawDatabase.ReadAsync(workspace.Store, workspace.Files, connection, readSql, 1, 30, ct);
            var name = (ToolJson.Str(args, "name") ?? "").Trim();
            if (name.Length == 0) name = table.Length > 0 ? table : "SQL 数据源";
            var id = (ToolJson.Str(args, "id") ?? "").Trim();
            if (id.Length == 0) id = "ds_" + Guid.NewGuid().ToString("N")[..8];
            else if (!IdPattern.IsMatch(id))
                return ToolJson.Error("数据源 id 只能包含字母、数字、下划线和短横线（最多 64 个字符）。");

            var datasource = new DataSourceDefinition
            {
                Id = id,
                Name = name,
                Project = ProjectDefaults.Normalize(ToolJson.Str(args, "project")),
                Description = ToolJson.Str(args, "description"),
                Type = connection.Type,
                ConnectionId = connection.Id,
                Table = table.Length > 0 ? table : null,
                DbSql = validatedSql,
                Columns = sample.Columns.Select(column => new DataSourceColumn { Name = column.Name, Type = column.Type }).ToList()
            };
            workspace.Store.Save(datasource);
            return ToolJson.Ok(new
            {
                saved = true,
                id = datasource.Id,
                name = datasource.Name,
                type = datasource.Type,
                project = datasource.Project,
                connection = connection.Id,
                table = datasource.Table,
                sql = datasource.DbSql,
                columns = datasource.Columns.Select(column => new { name = column.Name, type = column.Type }),
                note = $"Datasource saved. Use sourceId=\"{datasource.Id}\" in metric/table definitions; in run_query the datasource view is named \"{datasource.Id}\"."
            }, $"保存数据源 {datasource.Name}（{datasource.Columns.Count} 列）");
        }
        catch (Exception ex)
        {
            return ToolJson.Error(ex.Message);
        }
    }
}
