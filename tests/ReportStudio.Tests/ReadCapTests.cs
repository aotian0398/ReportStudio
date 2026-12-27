using Microsoft.Data.Sqlite;
using ReportStudio.Data;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// The process-wide read cap: reads that materialise rows in memory stop at
/// <see cref="DatabaseSourceReader.MaxRowsPerRead"/> and say so in the warnings.
/// </summary>
public class ReadCapTests
{
    private static void CreateSqlite(TestEnv env, int rows)
    {
        var path = env.PathOf("samples/上限测试.db");
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using (var create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);";
            create.ExecuteNonQuery();
        }

        for (var i = 1; i <= rows; i++)
        {
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO items (id, name) VALUES ($id, $name);";
            insert.Parameters.AddWithValue("$id", i);
            insert.Parameters.AddWithValue("$name", $"第{i}行");
            insert.ExecuteNonQuery();
        }
    }

    private static DataSourceDefinition Source() => new()
    {
        Id = "ds_cap",
        Name = "上限测试",
        Type = "sqlite",
        FilePath = "samples/上限测试.db",
        Table = "items"
    };

    [Fact]
    public void Read_stops_at_the_row_cap_and_says_so()
    {
        using var env = new TestEnv();
        CreateSqlite(env, 10);

        var table = new DatabaseSourceReader(env.Files) { MaxRowsPerRead = 3 }.Read(Source());

        Assert.Equal(3, table.Rows.Count);
        Assert.Contains(table.Warnings, warning => warning.Contains("读取行数上限"));
    }

    [Fact]
    public void Read_is_uncapped_by_default_and_a_lower_source_limit_wins()
    {
        using var env = new TestEnv();
        CreateSqlite(env, 10);

        Assert.Equal(10, new DatabaseSourceReader(env.Files).Read(Source()).Rows.Count);

        var limited = Source();
        limited.MaxRows = 2;
        var table = new DatabaseSourceReader(env.Files) { MaxRowsPerRead = 5 }.Read(limited);

        Assert.Equal(2, table.Rows.Count);
        Assert.DoesNotContain(table.Warnings, warning => warning.Contains("读取行数上限"));
    }

    [Fact]
    public void Columnar_reads_are_capped_too()
    {
        using var env = new TestEnv();
        CreateSqlite(env, 10);

        var reader = new DatabaseSourceReader(env.Files) { MaxRowsPerRead = 4 };
        var columnar = reader.QueryColumnar(Source(), "SELECT * FROM \"items\"");

        Assert.Equal(4, columnar.RowCount);
        Assert.Contains(columnar.Warnings, warning => warning.Contains("读取行数上限"));
    }
}
