using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Tables;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

public class TableCompareTests
{
    private static TableEngine Engine(TestEnv env) => new(env.Store, new XlsxService(env.Files));

    private static ReportSnapshot SnapshotWithTable(string tableId, string keyName, params (string Key, double Value)[] rows)
    {
        var table = new SnapshotTable();
        table.Columns.Add(new ColumnInfo { Name = keyName, Type = "Text" });
        table.Columns.Add(new ColumnInfo { Name = "送检数", Type = "Number" });
        foreach (var (key, value) in rows) table.Rows.Add(new object?[] { key, value });

        var snapshot = new ReportSnapshot
        {
            Id = "snap_prev",
            TemplateId = "tpl",
            Period = new PeriodInfo
            {
                Key = "2026-W45",
                Start = new DateTime(2026, 11, 9),
                End = new DateTime(2026, 11, 15),
                Granularity = "week"
            }
        };
        snapshot.Tables[tableId] = table;
        return snapshot;
    }

    private static TableDefinition Grouped(params TableColumn[] columns) => new()
    {
        Id = "tbl_cmp",
        Name = "站点对比",
        SourceId = TestEnv.SourceId,
        GroupBy = "类别",
        Columns = columns.ToList()
    };

    private static TableColumn CountColumn(string name = "送检数") =>
        new() { Name = name, Kind = "agg", Agg = "count" };

    [Fact]
    public void Aligns_previous_values_by_key_and_appends_missing_rows()
    {
        using var env = new TestEnv();
        var definition = Grouped(CountColumn());
        definition.CompareMode = "prev";
        var context = new SnapshotContext
        {
            Previous = SnapshotWithTable("tbl_cmp", "类别", ("甲", 2d), ("乙", 1d), ("丙", 5d))
        };

        using var db = new DuckDbSession();
        var table = Engine(env).Build(definition, db, null, context);

        Assert.Equal(new[] { "类别", "送检数", "送检数_上期" }, table.Columns.Select(c => c.Name));

        var jia = table.Rows.Single(r => (string)r[0]! == "甲");
        Assert.Equal(2d, jia[1]);
        Assert.Equal(2d, jia[2]); // previous value

        var bing = table.Rows.Single(r => (string)r[0]! == "丙");
        Assert.Null(bing[1]);       // no current data
        Assert.Equal(5d, bing[2]);
    }

    [Fact]
    public void Can_skip_rows_that_only_exist_in_the_snapshot()
    {
        using var env = new TestEnv();
        var definition = Grouped(CountColumn());
        definition.CompareMode = "prev";
        definition.CompareAppendMissing = false;
        var context = new SnapshotContext
        {
            Previous = SnapshotWithTable("tbl_cmp", "类别", ("甲", 2d), ("乙", 1d), ("丙", 5d))
        };

        using var db = new DuckDbSession();
        var table = Engine(env).Build(definition, db, null, context);

        Assert.Equal(2, table.Rows.Count);
        Assert.DoesNotContain(table.Rows, r => (string?)r[0] == "丙");
    }

    [Fact]
    public void Suffix_is_configurable_and_defaults_to_previous_year_label()
    {
        using var env = new TestEnv();
        var definition = Grouped(CountColumn());
        definition.CompareMode = "both";
        definition.CompareSuffix = "_上周";
        var context = new SnapshotContext
        {
            Previous = SnapshotWithTable("tbl_cmp", "类别", ("甲", 1d)),
            LastYear = SnapshotWithTable("tbl_cmp", "类别", ("甲", 9d))
        };

        using var db = new DuckDbSession();
        var table = Engine(env).Build(definition, db, null, context);

        Assert.Equal(new[] { "类别", "送检数", "送检数_上周", "送检数_同比" }, table.Columns.Select(c => c.Name));
        var jia = table.Rows.Single(r => (string)r[0]! == "甲");
        Assert.Equal(1d, jia[2]);
        Assert.Equal(9d, jia[3]);
    }

    [Fact]
    public void Expression_columns_can_reference_comparison_columns()
    {
        using var env = new TestEnv();
        var definition = Grouped(
            CountColumn(),
            new TableColumn { Name = "差值", Kind = "expression", Expression = "[送检数] - [送检数_上期]" });
        definition.CompareMode = "prev";
        var context = new SnapshotContext
        {
            Previous = SnapshotWithTable("tbl_cmp", "类别", ("甲", 2d), ("丙", 5d))
        };

        using var db = new DuckDbSession();
        var table = Engine(env).Build(definition, db, null, context);

        Assert.Equal(new[] { "类别", "送检数", "差值", "送检数_上期" }, table.Columns.Select(c => c.Name));

        var jia = table.Rows.Single(r => (string)r[0]! == "甲");
        Assert.Equal(0d, jia[2]);   // 2 - 2

        var bing = table.Rows.Single(r => (string)r[0]! == "丙");
        Assert.Equal(-5d, bing[2]); // 0 - 5
    }

    [Fact]
    public void Missing_snapshot_keeps_the_table_and_warns()
    {
        using var env = new TestEnv();
        var definition = Grouped(CountColumn());
        definition.CompareMode = "prev";

        using var db = new DuckDbSession();
        var table = Engine(env).Build(definition, db, null, new SnapshotContext());

        Assert.Equal(new[] { "类别", "送检数" }, table.Columns.Select(c => c.Name));
        Assert.Contains(table.Warnings, w => w.Contains("未找到上一期快照"));
    }

    [Fact]
    public void Missing_key_column_in_the_snapshot_warns()
    {
        using var env = new TestEnv();
        var definition = Grouped(CountColumn());
        definition.CompareMode = "prev";

        var snapshot = new ReportSnapshot { Id = "s", TemplateId = "tpl" };
        var table = new SnapshotTable();
        table.Columns.Add(new ColumnInfo { Name = "其他", Type = "Text" });
        table.Columns.Add(new ColumnInfo { Name = "送检数", Type = "Number" });
        snapshot.Tables["tbl_cmp"] = table;

        using var db = new DuckDbSession();
        var result = Engine(env).Build(definition, db, null, new SnapshotContext { Previous = snapshot });

        Assert.Equal(new[] { "类别", "送检数" }, result.Columns.Select(c => c.Name));
        Assert.Contains(result.Warnings, w => w.Contains("没有对齐键"));
    }
}
