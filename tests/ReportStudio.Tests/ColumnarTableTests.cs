using System.Diagnostics;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Tables;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

public class ColumnarTableTests
{
    [Fact]
    public void Builder_uses_dictionary_encoding_and_bounded_batches()
    {
        var columns = new List<ColumnInfo>
        {
            new() { Name = "company", Type = "Text" },
            new() { Name = "amount", Type = "Number" },
            new() { Name = "active", Type = "Bool" },
            new() { Name = "day", Type = "Date" },
            new() { Name = "note", Type = "Text" }
        };
        var builder = new ColumnarTableBuilder(columns, batchSize: 256);
        var baseDate = new DateTime(2026, 1, 1);
        for (var i = 0; i < 700; i++)
        {
            builder.AddRow(new object?[]
            {
                i % 2 == 0 ? "浦东" : "闵行",
                (double)i,
                i % 2 == 0,
                baseDate.AddDays(i),
                i % 10 == 0 ? null : "备注"
            });
        }

        var table = builder.Build("columnar");
        Assert.Equal(700, table.RowCount);
        Assert.Equal(3, table.Batches.Count);
        Assert.Equal(new[] { 256, 256, 188 }, table.Batches.Select(batch => batch.RowCount));

        var first = table.Batches[0];
        Assert.Equal(2, first.Columns[0].Dictionary.Length);
        Assert.Equal(256, first.Columns[0].TextCodes.Length);
        Assert.True(first.Columns[0].TextCodes.All(code => code is 0 or 1));
        Assert.Equal(0d, first.Columns[1].Numbers[0]);
        Assert.True(first.Columns[1].HasValue[0]);
        Assert.True(first.Columns[2].Flags[0]);
        Assert.Equal(baseDate, first.Columns[3].Dates[0]);
        Assert.Null(first.Columns[4].GetValue(0));
        Assert.Equal("备注", first.Columns[4].GetValue(1));
        Assert.Single(first.Columns[4].Dictionary);

        var roundTrip = table.ToTableData();
        Assert.Equal(700, roundTrip.Rows.Count);
        Assert.Equal("浦东", Convert.ToString(roundTrip.Rows[0][0]));
        Assert.Equal(699d, Convert.ToDouble(roundTrip.Rows[699][1]));
        Assert.Equal(baseDate.AddDays(699), Convert.ToDateTime(roundTrip.Rows[699][3]));
        Assert.Null(roundTrip.Rows[10][4]);
    }

    [Fact]
    public void Runtime_records_recent_queries_and_writes_slow_log()
    {
        var oldThreshold = DuckDbRuntime.SlowQueryThresholdMs;
        var oldPath = DuckDbRuntime.SlowLogPath;
        var logPath = Path.Combine(Path.GetTempPath(), $"rs-slow-{Guid.NewGuid():N}.jsonl");
        try
        {
            DuckDbRuntime.SlowQueryThresholdMs = 1;
            DuckDbRuntime.SlowLogPath = logPath;
            var watch = Stopwatch.StartNew();
            Thread.Sleep(5);
            DuckDbRuntime.Record("SELECT 42", watch, 1, null);

            Assert.Contains(DuckDbRuntime.RecentQueries(),
                trace => trace.Sql == "SELECT 42" && trace.Rows == 1 && !trace.Failed);
            Assert.True(File.Exists(logPath));
            Assert.Contains(File.ReadAllLines(logPath),
                line => line.Contains("SELECT 42") && line.Contains("elapsedMs"));
        }
        finally
        {
            DuckDbRuntime.SlowQueryThresholdMs = oldThreshold;
            DuckDbRuntime.SlowLogPath = oldPath;
            try { if (File.Exists(logPath)) File.Delete(logPath); } catch { /* temp cleanup */ }
        }
    }

    [Fact]
    public void Runtime_cancels_an_active_query_in_the_same_tenant()
    {
        var tenant = "cancel-" + Guid.NewGuid().ToString("N");
        using var session = new DuckDbSession();
        using var scope = DuckDbRuntime.BeginTenant(tenant);
        var task = Task.Factory.StartNew(() =>
        {
            try
            {
                session.Scalar("SELECT SUM(a.range * b.range) FROM range(100000) a CROSS JOIN range(100000) b");
                return "done";
            }
            catch
            {
                return "cancelled";
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        long? id = null;
        for (var i = 0; i < 200 && id is null; i++)
        {
            id = DuckDbRuntime.ActiveQueries(tenant).FirstOrDefault()?.Id;
            if (id is null) Thread.Sleep(10);
        }
        Assert.NotNull(id);
        Assert.True(DuckDbRuntime.CancelQuery(id!.Value, tenant));
        Assert.True(task.Wait(10_000));
        Assert.Equal("cancelled", task.Result);
        Assert.Empty(DuckDbRuntime.ActiveQueries(tenant));
    }

    [Fact]
    public void Runtime_filters_recent_queries_by_tenant_scope()
    {
        var watch = Stopwatch.StartNew();
        using (DuckDbRuntime.BeginTenant("tenant-a"))
            DuckDbRuntime.Record("SELECT 'tenant-a'", watch, 1, null);
        using (DuckDbRuntime.BeginTenant("tenant-b"))
            DuckDbRuntime.Record("SELECT 'tenant-b'", watch, 1, null);

        Assert.Contains(DuckDbRuntime.RecentQueries("tenant-a"),
            trace => trace.Sql == "SELECT 'tenant-a'");
        Assert.DoesNotContain(DuckDbRuntime.RecentQueries("tenant-a"),
            trace => trace.Sql == "SELECT 'tenant-b'");
        Assert.Contains(DuckDbRuntime.RecentQueries("tenant-b"),
            trace => trace.Sql == "SELECT 'tenant-b'");
        Assert.Empty(DuckDbRuntime.ActiveQueries("tenant-does-not-exist"));
    }

    [Fact]
    public void Tabular_view_and_snapshot_capture_work_from_columnar_data()
    {
        var original = new TableData { Name = "列式快照" };
        original.Columns.Add(new ColumnInfo { Name = "名称", Type = "Text" });
        original.Columns.Add(new ColumnInfo { Name = "数量", Type = "Number", Format = "#,##0" });
        original.Rows.Add(new object?[] { "甲", 1d });
        original.Rows.Add(new object?[] { "乙", 2d });
        original.SummaryRowIndex = 1;
        original.SummaryRowBold = true;

        var columnar = ColumnarTable.FromTableData(original);
        var view = (TabularTable)columnar;
        Assert.Equal("列式快照", view.Name);
        Assert.Equal(2, view.RowCount);
        Assert.Equal(1, view.SummaryRowIndex);
        Assert.True(view.SummaryRowBold);
        Assert.Equal(2d, view.GetValue(1, 1));
        Assert.Equal("乙", view.GetRow(1)[0]);

        var snapshot = SnapshotFactory.Create("tpl", "模板", null,
            new PeriodInfo { Key = "2026-W46" }, null, null,
            new Dictionary<string, MetricResult>(),
            new Dictionary<string, TabularTable> { ["tbl_col"] = view }, maxTableRows: 1);

        Assert.True(snapshot.Tables["tbl_col"].Truncated);
        Assert.Single(snapshot.Tables["tbl_col"].Rows);
        Assert.Equal("甲", snapshot.Tables["tbl_col"].Rows[0][0]);
        Assert.Equal(1d, snapshot.Tables["tbl_col"].Rows[0][1]);
    }

    [Fact]
    public void From_and_to_table_data_preserve_schema_and_values()
    {
        var original = new TableData
        {
            Name = "原始表",
            Columns =
            {
                new ColumnInfo { Name = "名称", Type = "Text", Format = null },
                new ColumnInfo { Name = "数量", Type = "Number", Format = "#,##0" }
            },
            Rows =
            {
                new object?[] { "甲", 1d },
                new object?[] { "乙", 2.5d },
                new object?[] { null, null }
            }
        };

        var columnar = ColumnarTable.FromTableData(original, batchSize: 512);
        Assert.Equal(3, columnar.RowCount);
        Assert.Equal("#,##0", columnar.Columns[1].Format);
        Assert.Equal(2, columnar.Batches[0].Columns[0].Dictionary.Length);

        var converted = columnar.ToTableData(maxRows: 2);
        Assert.Equal(2, converted.Rows.Count);
        Assert.Equal("甲", Convert.ToString(converted.Rows[0][0]));
        Assert.Equal(2.5d, Convert.ToDouble(converted.Rows[1][1]));
        Assert.Equal(new[] { "名称", "数量" }, converted.Columns.Select(column => column.Name));
        Assert.Equal("#,##0", converted.Columns[1].Format);
    }

    [Fact]
    public void Table_engine_build_columnar_direct_pushdown_returns_batches()
    {
        using var env = new TestEnv();
        var path = env.PathOf("samples/columnar-direct.db");
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE sales (company TEXT, qty REAL);
                INSERT INTO sales VALUES ('浦东', 10), ('浦东', 20), ('闵行', 5), ('闵行', 7);
                """;
            command.ExecuteNonQuery();
        }
        var source = new DataSourceDefinition
        {
            Id = "ds_columnar_direct",
            Name = "列式下推",
            Project = "默认项目",
            Type = "sqlite",
            FilePath = "samples/columnar-direct.db",
            Table = "sales",
            Columns =
            {
                new DataSourceColumn { Name = "company", Type = "Text" },
                new DataSourceColumn { Name = "qty", Type = "Number" }
            }
        };
        env.Store.DataSources.Add(source);
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var definition = new TableDefinition
        {
            Id = "tbl_columnar_direct",
            Name = "列式汇总",
            Project = "默认项目",
            SourceId = source.Id,
            GroupBy = "company",
            OrderBy = "数量合计",
            Descending = true,
            Columns =
            {
                new TableColumn { Name = "数量合计", Kind = "agg", Agg = "sum", Field = "qty" }
            }
        };
        using var db = new DuckDbSession();
        var columnar = new TableEngine(env.Store, xlsx).BuildColumnar(definition, db, null);

        Assert.Equal(2, columnar.RowCount);
        Assert.Equal(new[] { "company", "数量合计" }, columnar.Columns.Select(column => column.Name));
        var first = columnar.Batches[0];
        Assert.Equal(new[] { "浦东", "闵行" }, first.Columns[0].Dictionary);
        Assert.Equal(new[] { 30d, 12d }, columnar.EnumerateRows().Select(row => Convert.ToDouble(row[1])));
        var xlsxColumnar = xlsx.ReadColumnar(source, null);
        Assert.Equal(4, xlsxColumnar.RowCount);
    }
}
