using Microsoft.Data.Sqlite;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public class DatabaseSourceTests
{
    private static string CreateSqlite(TestEnv env)
    {
        var path = env.PathOf("samples/测试数据库.db");
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE items (
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                amount REAL,
                created_at TEXT
            );
            INSERT INTO items (id, name, amount, created_at) VALUES
                (1, '甲', 1.5, '2026-01-05'),
                (2, '乙', 2.5, '2026-02-06'),
                (3, '丙', 3.5, '2026-03-07');
            """;
        command.ExecuteNonQuery();
        return path;
    }

    private static DataSourceDefinition Source(string filePath = "samples/测试数据库.db") => new()
    {
        Id = "ds_sqlite",
        Name = "SQLite 测试",
        Type = "sqlite",
        FilePath = filePath,
        Table = "items"
    };

    [Fact]
    public void Reads_a_sqlite_table()
    {
        using var env = new TestEnv();
        CreateSqlite(env);

        var table = new XlsxService(env.Files).Read(Source());

        Assert.Equal(new[] { "id", "name", "amount", "created_at" }, table.Columns.Select(c => c.Name));
        Assert.Equal(new[] { "Number", "Text", "Number", "Text" }, table.Columns.Select(c => c.Type));
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(1d, table.Rows[0][0]);
        Assert.Equal("甲", table.Rows[0][1]);
        Assert.Equal(1.5d, table.Rows[0][2]);
    }

    [Fact]
    public void Inspect_substitutes_parameters_in_database_query_sql()
    {
        using var env = new TestEnv();
        CreateSqlite(env);
        var source = Source();
        source.Table = null;
        source.DbSql = "SELECT name, amount FROM items WHERE amount >= {{p:min}}";

        var info = new DatabaseSourceReader(env.Files).Inspect(source,
            new Dictionary<string, string> { ["min"] = "2" });

        Assert.Equal(new[] { "name", "amount" }, info.Columns);
    }

    [Fact]
    public void Sqlite_preview_honours_limit_and_column_selection()
    {
        using var env = new TestEnv();
        CreateSqlite(env);
        var source = Source();
        source.SelectedColumns = new List<string> { "name", "amount" };
        source.MaxRows = 2;

        var preview = new XlsxService(env.Files).Preview(source, 10);

        Assert.Equal(new[] { "name", "amount" }, preview.Columns.Select(c => c.Name));
        Assert.Equal(2, preview.TotalRows);
        Assert.Equal(2, preview.Rows.Count);
        Assert.Equal("甲", preview.Rows[0][0]);
    }

    [Fact]
    public void Database_preview_stops_at_the_limit_and_marks_truncated()
    {
        using var env = new TestEnv();
        CreateSqlite(env);

        var preview = new XlsxService(env.Files).Preview(Source(), 2);

        Assert.Equal(new[] { "id", "name", "amount", "created_at" }, preview.Columns.Select(c => c.Name));
        Assert.Equal(2, preview.Rows.Count);
        Assert.Equal(1d, preview.Rows[0][0]);
        Assert.True(preview.Truncated);
        Assert.Null(preview.TotalRows);
    }

    [Fact]
    public void Small_database_preview_reports_the_exact_total()
    {
        using var env = new TestEnv();
        CreateSqlite(env);

        var preview = new XlsxService(env.Files).Preview(Source(), 10);

        Assert.Equal(3, preview.Rows.Count);
        Assert.False(preview.Truncated);
        Assert.Equal(3, preview.TotalRows);
    }

    [Fact]
    public void Database_preview_applies_post_read_row_filter_on_a_bounded_scan()
    {
        using var env = new TestEnv();
        CreateSqlite(env);
        var source = Source();
        source.RowFilterSql = "\"amount\" >= 2";

        var preview = new XlsxService(env.Files).Preview(source, 10);

        Assert.Equal(2, preview.Rows.Count);
        Assert.Equal("乙", Convert.ToString(preview.Rows[0][1]));
        Assert.False(preview.Truncated);
        Assert.Equal(2, preview.TotalRows);
    }

    [Fact]
    public void Database_schema_read_returns_columns_without_rows()
    {
        using var env = new TestEnv();
        CreateSqlite(env);

        var columns = new XlsxService(env.Files).ReadSchema(Source());

        Assert.Equal(new[] { "id", "name", "amount", "created_at" }, columns.Select(c => c.Name));
        Assert.Equal("Number", columns[0].Type);
        Assert.Equal("Text", columns[1].Type);
    }

    [Fact]
    public void Sqlite_query_and_filters_are_applied()
    {
        using var env = new TestEnv();
        CreateSqlite(env);
        var source = Source();
        source.Table = null;
        source.DbSql = "SELECT name, amount FROM items WHERE amount >= 2";
        source.Filters.Add(new FilterDefinition { Field = "name", Operator = "=", Value = "乙" });

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(new[] { "name", "amount" }, table.Columns.Select(c => c.Name));
        var row = Assert.Single(table.Rows);
        Assert.Equal("乙", row[0]);
        Assert.Equal(2.5d, row[1]);
    }

    [Fact]
    public void Sqlite_connection_string_is_supported()
    {
        using var env = new TestEnv();
        var path = CreateSqlite(env);
        var source = Source();
        source.FilePath = "";
        source.ConnectionString = $"Data Source={path};Mode=ReadOnly";

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(3, table.Rows.Count);
    }

    [Fact]
    public void Inspects_sqlite_tables_and_columns()
    {
        using var env = new TestEnv();
        CreateSqlite(env);

        var info = new DatabaseSourceReader(env.Files).Inspect(Source());

        Assert.Contains("items", info.Tables);
        Assert.Equal(new[] { "id", "name", "amount", "created_at" }, info.Columns);
    }

    [Fact]
    public void Rejects_invalid_table_identifiers()
    {
        using var env = new TestEnv();
        CreateSqlite(env);
        var source = Source();
        source.Table = "items; DROP TABLE items";

        var error = Assert.Throws<InvalidOperationException>(() => new XlsxService(env.Files).Read(source));

        Assert.Contains("表名", error.Message);
    }

    [Fact]
    public void Sqlite_source_works_with_metric_and_table_engines()
    {
        using var env = new TestEnv();
        CreateSqlite(env);
        env.Store.DataSources.Add(Source());
        var xlsx = new XlsxService(env.Files);

        using (var db = new DuckDbSession())
        {
            var metric = new MetricEngine(env.Store, xlsx).EvaluateDefinition(new MetricDefinition
            {
                Id = "m_db_amount",
                Name = "SQLite 金额合计",
                SourceId = "ds_sqlite",
                Agg = "sum",
                Field = "amount"
            }, db, null);
            Assert.Equal(7.5d, Convert.ToDouble(metric.Value));
        }

        using (var db = new DuckDbSession())
        {
            var data = new TableEngine(env.Store, xlsx).Build(new TableDefinition
            {
                Id = "tbl_db",
                Name = "SQLite 汇总",
                SourceId = "ds_sqlite",
                GroupBy = "name",
                Columns =
                {
                    new TableColumn { Name = "数量", Kind = "agg", Agg = "count" },
                    new TableColumn { Name = "金额", Kind = "agg", Agg = "sum", Field = "amount" }
                }
            }, db, null);

            Assert.Equal(new[] { "name", "数量", "金额" }, data.Columns.Select(c => c.Name));
            Assert.Equal(3, data.Rows.Count);
        }
    }
}
