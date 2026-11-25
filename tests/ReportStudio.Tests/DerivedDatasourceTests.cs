using ClosedXML.Excel;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Derived datasources: a SQL over other datasources becomes a datasource itself, and its
/// dependencies are refreshed first (recursively) so an edited workbook is picked up.
/// </summary>
public sealed class DerivedDatasourceTests : IDisposable
{
    private readonly TestEnv _env;

    public DerivedDatasourceTests() => _env = new TestEnv();

    private XlsxService Xlsx() => new(_env.Files, _env.Store);

    private DataSourceDefinition AddDerived(string id, IEnumerable<string> sources, string sql)
    {
        var source = new DataSourceDefinition
        {
            Id = id,
            Name = id,
            Project = "测试项目",
            Type = "derived",
            SourceIds = sources.ToList(),
            CustomSql = sql
        };
        _env.Store.DataSources.Add(source);
        return source;
    }

    [Fact]
    public void Derived_source_filters_its_dependency()
    {
        var derived = AddDerived("ds_derived", new[] { TestEnv.SourceId },
            "SELECT \"类别\", COUNT(*) AS \"条数\" FROM \"ds_test\" GROUP BY \"类别\" ORDER BY \"类别\"");

        var table = Xlsx().Read(derived);

        Assert.Equal(new[] { "类别", "条数" }, table.Columns.Select(c => c.Name));
        Assert.Equal(2, table.Rows.Count);

        // 甲 has two rows, 乙 has one; look them up by label instead of relying on collation.
        var counts = table.Rows.ToDictionary(
            row => Convert.ToString(row[0])!,
            row => Convert.ToDouble(row[1]));
        Assert.Equal(2d, counts["甲"]);
        Assert.Equal(1d, counts["乙"]);
    }

    [Fact]
    public void Derived_source_can_join_two_dependencies()
    {
        var derived = AddDerived("ds_join", new[] { TestEnv.SourceId, TestEnv.MapSourceId },
            """
            SELECT t."名称", m."负责人"
            FROM "ds_test" AS t
            LEFT JOIN "ds_map" AS m ON t."类别" = m."类别"
            ORDER BY t."名称"
            """);

        var table = Xlsx().Read(derived);

        Assert.Equal(new[] { "名称", "负责人" }, table.Columns.Select(c => c.Name));
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal("张三", Convert.ToString(table.Rows[0][1]));  // A/甲 has an owner
        Assert.Null(table.Rows[1][1]);                              // B/乙 has none
    }

    [Fact]
    public void Dependencies_refresh_before_the_derived_source()
    {
        var derived = AddDerived("ds_refresh", new[] { TestEnv.SourceId }, "SELECT * FROM \"ds_test\"");
        var xlsx = Xlsx();

        Assert.Equal(3, xlsx.Read(derived).Rows.Count);

        // Change the upstream workbook; the cached file read must be invalidated and the
        // derived SQL re-run against the new rows.
        using (var wb = new XLWorkbook(_env.WorkbookPath))
        {
            var ws = wb.Worksheet("明细");
            ws.Cell(5, 1).Value = "D";
            ws.Cell(5, 2).Value = "乙";
            ws.Cell(5, 3).Value = 4;
            ws.Cell(5, 4).Value = new DateTime(2026, 4, 8);
            wb.Save();
        }

        Assert.Equal(4, xlsx.Read(derived).Rows.Count);
    }

    [Fact]
    public void Derived_source_can_build_on_another_derived_source()
    {
        AddDerived("ds_layer1", new[] { TestEnv.SourceId },
            "SELECT \"类别\", COUNT(*) AS \"条数\" FROM \"ds_test\" GROUP BY \"类别\"");
        var layer2 = AddDerived("ds_layer2", new[] { "ds_layer1" },
            "SELECT COUNT(*) AS \"分组数\" FROM \"ds_layer1\"");

        var table = Xlsx().Read(layer2);

        var row = Assert.Single(table.Rows);
        Assert.Equal(2d, Convert.ToDouble(row[0]));
    }

    [Fact]
    public void Dependency_cycle_is_rejected()
    {
        var first = AddDerived("ds_cycle_a", new[] { "ds_cycle_b" }, "SELECT * FROM \"ds_cycle_b\"");
        AddDerived("ds_cycle_b", new[] { "ds_cycle_a" }, "SELECT * FROM \"ds_cycle_a\"");

        var error = Assert.Throws<InvalidOperationException>(() => Xlsx().Read(first));
        Assert.Contains("循环依赖", error.Message);
    }

    [Fact]
    public void Missing_dependency_or_sql_gives_a_clear_error()
    {
        var withoutSources = new DataSourceDefinition
        {
            Id = "ds_no_sources", Name = "无依赖", Type = "derived", CustomSql = "SELECT 1"
        };
        Assert.Contains("依赖数据源", Assert.Throws<InvalidOperationException>(() => Xlsx().Read(withoutSources)).Message);

        var withoutSql = new DataSourceDefinition
        {
            Id = "ds_no_sql", Name = "无SQL", Type = "derived", SourceIds = { TestEnv.SourceId }
        };
        Assert.Contains("需要填写 SQL", Assert.Throws<InvalidOperationException>(() => Xlsx().Read(withoutSql)).Message);

        var unknown = new DataSourceDefinition
        {
            Id = "ds_unknown", Name = "未知依赖", Type = "derived",
            SourceIds = { "ds_missing" }, CustomSql = "SELECT 1"
        };
        Assert.Contains("不存在", Assert.Throws<InvalidOperationException>(() => Xlsx().Read(unknown)).Message);
    }

    [Fact]
    public void Metrics_and_tables_can_read_a_derived_source()
    {
        AddDerived("ds_metric", new[] { TestEnv.SourceId },
            "SELECT \"名称\", \"类别\", \"数量\", \"日期\" FROM \"ds_test\" WHERE \"类别\" = '甲'");
        _env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_derived", Name = "派生行数", SourceId = "ds_metric", Agg = "count", Format = "#,##0"
        });
        _env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_derived", Name = "派生前两行", SourceId = "ds_metric",
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } },
            Limit = 2
        });

        var xlsx = Xlsx();
        using var db = new DuckDbSession();
        var metric = new Metrics.MetricEngine(_env.Store, xlsx).Evaluate("m_derived", db, null);
        Assert.Equal("2", metric.Display);

        var table = new TableEngine(_env.Store, xlsx).Build("tbl_derived", db, null);
        Assert.Equal(2, table.Rows.Count);
    }

    [Fact]
    public void Computed_columns_are_applied_to_a_derived_source()
    {
        var derived = AddDerived("ds_cc_derived", new[] { TestEnv.SourceId },
            "SELECT \"名称\", \"数量\" FROM \"ds_test\" ORDER BY \"名称\"");
        derived.ComputedColumns.Add(new ComputedColumn
        {
            Name = "数量x10",
            Expression = "\"数量\" * 10",
            Format = "#,##0"
        });

        var table = Xlsx().Read(derived);

        Assert.Equal(new[] { "名称", "数量", "数量x10" }, table.Columns.Select(c => c.Name));
        var byName = table.Rows.ToDictionary(
            row => Convert.ToString(row[0])!,
            row => Convert.ToDouble(row[2]));
        Assert.Equal(10d, byName["A"]);   // A: 1 * 10
        Assert.Equal(30d, byName["C"]);   // C: 3 * 10
    }

    [Fact]
    public void Derived_sql_can_be_a_multi_statement_script()
    {
        var derived = AddDerived("ds_script", new[] { TestEnv.SourceId },
            """
            CREATE TEMP TABLE big AS SELECT "名称", "类别", "数量" FROM "ds_test" WHERE "数量" >= 2;
            SELECT "类别", SUM("数量") AS "合计" FROM big GROUP BY "类别" ORDER BY "类别"
            """);

        var table = Xlsx().Read(derived);

        var totals = table.Rows.ToDictionary(r => Convert.ToString(r[0])!, r => Convert.ToDouble(r[1]));
        Assert.Equal(2, totals.Count);
        Assert.Equal(3d, totals["甲"]);   // C: 3
        Assert.Equal(2d, totals["乙"]);   // B: 2
    }

    public void Dispose() => _env.Dispose();
}
