using Microsoft.Data.Sqlite;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public sealed class DatabaseConnectionTests
{
    private static void CreateSqlite(TestEnv env, string relativePath, string value)
    {
        var path = env.PathOf(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE sales (id INTEGER PRIMARY KEY, company TEXT, qty REAL);" +
                              $"INSERT INTO sales VALUES (1, '{value}', 10), (2, '{value}', 20);";
        command.ExecuteNonQuery();
    }

    private static DatabaseConnection Connection(string filePath) => new()
    {
        Id = "conn_shared",
        Name = "共享测试库",
        Project = "默认项目",
        Type = "sqlite",
        FilePath = filePath
    };

    [Fact]
    public void Datasource_resolves_shared_connection_and_follows_profile_changes()
    {
        using var env = new TestEnv();
        CreateSqlite(env, "samples/shared-a.db", "甲");
        CreateSqlite(env, "samples/shared-b.db", "乙");
        var connection = env.Store.Save(Connection("samples/shared-a.db"));
        var source = new DataSourceDefinition
        {
            Id = "ds_shared",
            Name = "共享连接数据源",
            Project = "默认项目",
            Type = "sqlite",
            ConnectionId = connection.Id,
            Table = "sales"
        };
        env.Store.Save(source);
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);

        var first = xlsx.Read(source);
        Assert.Equal(2, first.Rows.Count);
        Assert.Equal("甲", Convert.ToString(first.Rows[0][1]));

        // Editing the shared profile changes what every referencing datasource sees without
        // editing the datasource itself.
        connection.FilePath = "samples/shared-b.db";
        env.Store.Save(connection);
        var second = xlsx.Read(source);
        Assert.Equal("乙", Convert.ToString(second.Rows[0][1]));

        var columnar = xlsx.ReadColumnar(source);
        Assert.Equal(2, columnar.RowCount);
        Assert.Equal("乙", Convert.ToString(columnar.Batches[0].Columns[1].GetValue(0)));

        // The shared profile also survives a store reload.
        var reloaded = new ReportStore(env.Paths);
        Assert.Contains(reloaded.DatabaseConnections, item => item.Id == "conn_shared" && item.FilePath == "samples/shared-b.db");
    }

    [Fact]
    public void Datasource_scan_and_table_engine_use_shared_connection()
    {
        using var env = new TestEnv();
        CreateSqlite(env, "samples/shared-table.db", "丙");
        var connection = env.Store.Save(Connection("samples/shared-table.db"));
        var source = new DataSourceDefinition
        {
            Id = "ds_shared_table",
            Name = "共享连接表格源",
            Project = "默认项目",
            Type = "sqlite",
            ConnectionId = connection.Id,
            Table = "sales",
            Columns =
            {
                new DataSourceColumn { Name = "company", Type = "Text" },
                new DataSourceColumn { Name = "qty", Type = "Number" }
            }
        };
        env.Store.Save(source);
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var reader = new DatabaseSourceReader(env.Files, env.Store);
        var inspect = reader.Inspect(source);
        Assert.Contains("sales", inspect.Tables);

        var table = new TableDefinition
        {
            Id = "tbl_shared_table",
            Name = "共享连接汇总",
            Project = "默认项目",
            SourceId = source.Id,
            GroupBy = "company",
            Columns =
            {
                new TableColumn { Name = "数量合计", Kind = "agg", Agg = "sum", Field = "qty" }
            }
        };
        using var db = new DuckDbSession();
        var result = new TableEngine(env.Store, xlsx).Build(table, db, null);
        var row = Assert.Single(result.Rows);
        Assert.Equal("丙", Convert.ToString(row[0]));
        Assert.Equal(30d, Convert.ToDouble(row[1]));
    }

    [Fact]
    public void Missing_referenced_connection_is_reported()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_missing_conn",
            Name = "丢失连接",
            Project = "默认项目",
            Type = "sqlite",
            ConnectionId = "conn_missing",
            Table = "sales"
        };
        env.Store.Save(source);
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var error = Assert.Throws<InvalidOperationException>(() => xlsx.Read(source));
        Assert.Contains("数据库连接不存在", error.Message);
    }
}
