using ReportStudio.Data;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>Gated on RS_TEST_PG like the other PostgreSQL tests.</summary>
public class PostgresDatasourceTests
{
    [Fact]
    public void Reads_rows_through_a_postgres_datasource()
    {
        var connection = Environment.GetEnvironmentVariable("RS_TEST_PG");
        if (string.IsNullOrWhiteSpace(connection)) return;

        using var env = new TestEnv();
        var reader = new DatabaseSourceReader(env.Files);
        var table = reader.Read(new DataSourceDefinition
        {
            Id = "ds_pg",
            Name = "PG",
            Type = "postgres",
            ConnectionString = connection,
            DbSql = "SELECT 1 AS one, 'x' AS label"
        });

        Assert.Equal(new[] { "one", "label" }, table.Columns.Select(c => c.Name));
        Assert.Single(table.Rows);
    }
}
