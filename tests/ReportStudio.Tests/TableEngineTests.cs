using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public class TableEngineTests
{
    private static TableEngine Engine(TestEnv env) => new(env.Store, new XlsxService(env.Files));

    private static TableData Build(TestEnv env, TableDefinition definition, IReadOnlyDictionary<string, string>? parameters = null)
    {
        using var db = new DuckDbSession();
        return Engine(env).Build(definition, db, parameters);
    }

    private static TableDefinition Detail(params TableColumn[] columns) => new()
    {
        Id = "tbl_detail",
        Name = "明细",
        SourceId = TestEnv.SourceId,
        Columns = columns.ToList()
    };

    private static TableDefinition Grouped(params TableColumn[] columns) => new()
    {
        Id = "tbl_grouped",
        Name = "汇总",
        SourceId = TestEnv.SourceId,
        GroupBy = "类别",
        Columns = columns.ToList()
    };

    // ------------------------------------------------------------ detail

    [Fact]
    public void Detail_table_keeps_source_order_and_types()
    {
        using var env = new TestEnv();
        var data = Build(env, Detail(
            new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
            new TableColumn { Name = "数量", Kind = "field", Field = "数量" },
            new TableColumn { Name = "日期", Kind = "field", Field = "日期" }));

        Assert.Equal(new[] { "名称", "数量", "日期" }, data.Columns.Select(c => c.Name));
        Assert.Equal(new[] { "Text", "Number", "Date" }, data.Columns.Select(c => c.Type));
        Assert.Equal(new[] { "A", "B", "C" }, data.Rows.Select(r => r[0]));
        Assert.All(data.Rows, r => Assert.IsType<DateTime>(r[2]));
    }

    [Fact]
    public void Detail_table_over_custom_sql_source_does_not_leak_internal_row()
    {
        using var env = new TestEnv();
        env.Store.DataSources.Add(new DataSourceDefinition
        {
            Id = "ds_custom_sql",
            Name = "自定义 SQL 数据源",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            HeaderRow = 1,
            CustomSql = "select * from __raw"
        });

        var data = Build(env, new TableDefinition
        {
            Id = "tbl_custom",
            Name = "自定义 SQL 明细",
            SourceId = "ds_custom_sql",
            Columns =
            {
                new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
                new TableColumn { Name = "数量", Kind = "field", Field = "数量" }
            }
        });

        Assert.Equal(new[] { "名称", "数量" }, data.Columns.Select(c => c.Name));
        Assert.Equal(new[] { "A", "B", "C" }, data.Rows.Select(r => r[0]));
    }

    [Fact]
    public void Detail_table_applies_filters_sort_and_limit()
    {
        using var env = new TestEnv();
        var definition = Detail(
            new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
            new TableColumn { Name = "数量", Kind = "field", Field = "数量" });
        definition.Filters.Add(new FilterDefinition { Field = "类别", Operator = "=", Value = "甲" });
        definition.OrderBy = "数量";
        definition.Descending = true;
        definition.Limit = 1;

        var data = Build(env, definition);

        Assert.Single(data.Rows);
        Assert.Equal("C", data.Rows[0][0]);
        Assert.Equal(3d, data.Rows[0][1]);
    }

    [Fact]
    public void Detail_filters_can_use_parameters()
    {
        using var env = new TestEnv();
        var definition = Detail(new TableColumn { Name = "名称", Kind = "field", Field = "名称" });
        definition.Filters.Add(new FilterDefinition { Field = "数量", Operator = ">=", Value = "{{p:min}}" });

        var data = Build(env, definition, new Dictionary<string, string> { ["min"] = "2" });

        Assert.Equal(new[] { "B", "C" }, data.Rows.Select(r => r[0]));
    }

    // ------------------------------------------------------------ grouped

    [Fact]
    public void Grouped_table_aggregates_and_computes_expression_columns()
    {
        using var env = new TestEnv();
        var definition = Grouped(
            new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" },
            new TableColumn { Name = "数量合计", Kind = "agg", Agg = "sum", Field = "数量" },
            new TableColumn { Name = "单台均值", Kind = "agg", Agg = "avg", Field = "数量" },
            new TableColumn { Name = "占比", Kind = "expression", Expression = "[数量合计] / [送检数]" });
        definition.OrderBy = "送检数";
        definition.Descending = true;

        var data = Build(env, definition);

        Assert.Equal(new[] { "类别", "送检数", "数量合计", "单台均值", "占比" }, data.Columns.Select(c => c.Name));
        Assert.Equal(new[] { "Text", "Number", "Number", "Number", "Number" }, data.Columns.Select(c => c.Type));
        Assert.Equal(2, data.Rows.Count);

        Assert.Equal("甲", data.Rows[0][0]);
        Assert.Equal(2d, data.Rows[0][1]);
        Assert.Equal(4d, data.Rows[0][2]);
        Assert.Equal(2d, data.Rows[0][3]);
        Assert.Equal(2d, data.Rows[0][4]);

        Assert.Equal("乙", data.Rows[1][0]);
        Assert.Equal(1d, data.Rows[1][1]);
    }

    [Fact]
    public void Grouped_table_defaults_to_group_order()
    {
        using var env = new TestEnv();
        var implicitOrder = Build(env, Grouped(new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" }));

        var explicitDefinition = Grouped(new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" });
        explicitDefinition.OrderBy = "类别";
        var explicitOrder = Build(env, explicitDefinition);

        Assert.Equal(2, implicitOrder.Rows.Count);
        Assert.Equal(explicitOrder.Rows.Select(r => r[0]), implicitOrder.Rows.Select(r => r[0]));
    }

    [Fact]
    public void Grouped_table_can_sort_by_an_expression_column()
    {
        using var env = new TestEnv();
        var definition = Grouped(
            new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" },
            new TableColumn { Name = "数量合计", Kind = "agg", Agg = "sum", Field = "数量" },
            new TableColumn { Name = "评分", Kind = "expression", Expression = "[送检数] * 10 + [数量合计]" });
        definition.OrderBy = "评分";
        definition.Limit = 1;

        var data = Build(env, definition);

        Assert.Single(data.Rows);
        Assert.Equal("乙", data.Rows[0][0]); // 1*10+2 = 12 < 2*10+4 = 24
        Assert.Equal(12d, data.Rows[0][3]);
    }

    [Fact]
    public void Grouped_table_supports_distinct_and_concat()
    {
        using var env = new TestEnv();
        var definition = Grouped(
            new TableColumn { Name = "名称数", Kind = "agg", Agg = "countDistinct", Field = "名称" },
            new TableColumn { Name = "名称串接", Kind = "agg", Agg = "concat", Field = "名称" });
        definition.OrderBy = "类别";

        var data = Build(env, definition);

        var jia = data.Rows.Single(r => (string)r[0]! == "甲");
        Assert.Equal(2d, jia[1]);
        Assert.Equal("A、C", jia[2]);
        Assert.Equal("Text", data.Columns[2].Type);
    }

    // ------------------------------------------------------------ lookup

    [Fact]
    public void Builds_by_id_or_name()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(Grouped(new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" }));
        env.Store.SaveAll();

        var store = new ReportStore(env.Paths);
        var engine = new TableEngine(store, new XlsxService(env.Files));
        using var db = new DuckDbSession();

        Assert.Equal(2, engine.Build("tbl_grouped", db, null).Rows.Count);
        Assert.Equal(2, engine.Build("汇总", db, null).Rows.Count);
        Assert.Throws<KeyNotFoundException>(() => engine.Build("tbl_missing", db, null));
    }

    // ------------------------------------------------------------ validation

    [Fact]
    public void Rejects_aggregate_columns_in_a_detail_table()
    {
        using var env = new TestEnv();
        var definition = Detail(new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" });

        var error = Assert.Throws<InvalidOperationException>(() => Build(env, definition));
        Assert.Contains("分组字段", error.Message);
    }

    [Fact]
    public void Rejects_detail_columns_in_a_grouped_table()
    {
        using var env = new TestEnv();
        var definition = Grouped(new TableColumn { Name = "名称", Kind = "field", Field = "名称" });

        var error = Assert.Throws<InvalidOperationException>(() => Build(env, definition));
        Assert.Contains("分组汇总表", error.Message);
    }

    [Fact]
    public void Rejects_duplicate_column_names()
    {
        using var env = new TestEnv();
        var definition = Detail(
            new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
            new TableColumn { Name = "名称", Kind = "field", Field = "类别" });

        Assert.Contains("列名重复", Assert.Throws<InvalidOperationException>(() => Build(env, definition)).Message);
    }

    [Fact]
    public void Rejects_unknown_fields()
    {
        using var env = new TestEnv();
        var definition = Detail(new TableColumn { Name = "不存在", Kind = "field", Field = "不存在" });

        Assert.Contains("不存在字段", Assert.Throws<InvalidOperationException>(() => Build(env, definition)).Message);
    }

    [Fact]
    public void Rejects_expressions_that_reference_unknown_columns()
    {
        using var env = new TestEnv();
        var definition = Grouped(
            new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" },
            new TableColumn { Name = "比率", Kind = "expression", Expression = "[送检数] / [没有这列]" });

        Assert.Contains("不存在的列", Assert.Throws<InvalidOperationException>(() => Build(env, definition)).Message);
    }

    [Fact]
    public void Rejects_expressions_that_reference_a_later_expression_column()
    {
        using var env = new TestEnv();
        var definition = Grouped(
            new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" },
            new TableColumn { Name = "甲", Kind = "expression", Expression = "[乙] + 1" },
            new TableColumn { Name = "乙", Kind = "expression", Expression = "[送检数] * 2" });

        Assert.Contains("只能引用它前面", Assert.Throws<InvalidOperationException>(() => Build(env, definition)).Message);
    }

    [Fact]
    public void Aggregate_columns_can_carry_their_own_filter()
    {
        using var env = new TestEnv();
        var definition = Grouped(
            new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" },
            new TableColumn
            {
                Name = "大额数", Kind = "agg", Agg = "count",
                Filters = { new FilterDefinition { Field = "数量", Operator = ">=", Value = "2" } }
            },
            new TableColumn { Name = "大额占比", Kind = "expression", Expression = "[大额数] / [送检数]" });
        definition.OrderBy = "送检数";
        definition.Descending = true;

        var data = Build(env, definition);

        var jia = data.Rows.Single(r => (string)r[0]! == "甲");
        Assert.Equal(2d, jia[1]);
        Assert.Equal(1d, jia[2]);
        Assert.Equal(0.5d, jia[3]);

        var yi = data.Rows.Single(r => (string)r[0]! == "乙");
        Assert.Equal(1d, yi[1]);
        Assert.Equal(1d, yi[2]);
        Assert.Equal(1d, yi[3]);
    }

    [Fact]
    public void Column_and_table_filters_bind_parameters_in_order()
    {
        using var env = new TestEnv();
        var definition = Grouped(
            new TableColumn
            {
                Name = "指定名称数", Kind = "agg", Agg = "count",
                Filters = { new FilterDefinition { Field = "名称", Operator = "=", Value = "{{p:name}}" } }
            });
        definition.Filters.Add(new FilterDefinition { Field = "数量", Operator = ">=", Value = "{{p:min}}" });

        var data = Build(env, definition, new Dictionary<string, string> { ["name"] = "C", ["min"] = "2" });

        var jia = data.Rows.Single(r => (string)r[0]! == "甲");
        Assert.Equal(1d, jia[1]);
    }

    [Fact]
    public void Warns_when_nothing_matches()
    {
        using var env = new TestEnv();
        var definition = Detail(new TableColumn { Name = "名称", Kind = "field", Field = "名称" });
        definition.Filters.Add(new FilterDefinition { Field = "类别", Operator = "=", Value = "不存在" });

        var data = Build(env, definition);

        Assert.Empty(data.Rows);
        Assert.Contains(data.Warnings, w => w.Contains("没有匹配的数据行"));
    }

    // ------------------------------------------------------------ joins

    [Fact]
    public void Inner_join_reads_columns_from_both_sources()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_join",
            Name = "关联",
            SourceId = TestEnv.SourceId,
            Joins =
            {
                new TableJoin
                {
                    SourceId = TestEnv.MapSourceId,
                    Alias = "m",
                    Type = "inner",
                    On = { new JoinField { Left = "ds_test.类别", Right = "m.类别" } }
                }
            },
            Columns =
            {
                new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
                new TableColumn { Name = "负责人", Kind = "field", Field = "m.负责人" }
            }
        };

        var data = Build(env, definition);

        Assert.Equal(2, data.Rows.Count); // only 甲 rows join with the map
        Assert.All(data.Rows, row => Assert.Equal("张三", row[1]));
    }

    [Fact]
    public void Left_join_keeps_unmatched_rows()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_left",
            Name = "左关联",
            SourceId = TestEnv.SourceId,
            Joins =
            {
                new TableJoin
                {
                    SourceId = TestEnv.MapSourceId,
                    Alias = "m",
                    Type = "left",
                    On = { new JoinField { Left = "ds_test.类别", Right = "m.类别" } }
                }
            },
            Columns =
            {
                new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
                new TableColumn { Name = "负责人", Kind = "field", Field = "m.负责人" }
            }
        };

        var data = Build(env, definition);

        Assert.Equal(3, data.Rows.Count);
        Assert.Null(data.Rows.Single(r => (string)r[0]! == "B")[1]);
    }

    [Fact]
    public void Ambiguous_fields_must_be_qualified()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_amb",
            Name = "歧义",
            SourceId = TestEnv.SourceId,
            Joins = { new TableJoin { SourceId = TestEnv.MapSourceId, Alias = "m", On = { new JoinField { Left = "ds_test.类别", Right = "m.类别" } } } },
            Columns = { new TableColumn { Name = "类别", Kind = "field", Field = "类别" } }
        };

        var error = Assert.Throws<InvalidOperationException>(() => Build(env, definition));
        Assert.Contains("多个来源", error.Message);
    }

    [Fact]
    public void Joined_fields_can_be_grouped_and_aggregated()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_group_join",
            Name = "分组关联",
            SourceId = TestEnv.SourceId,
            GroupBy = "ds_test.类别",
            Joins = { new TableJoin { SourceId = TestEnv.MapSourceId, Alias = "m", Type = "left", On = { new JoinField { Left = "ds_test.类别", Right = "m.类别" } } } },
            Columns =
            {
                new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" },
                new TableColumn { Name = "负责人", Kind = "agg", Agg = "concat", Field = "m.负责人" }
            },
            OrderBy = "送检数",
            Descending = true
        };

        var data = Build(env, definition);

        Assert.Equal("类别", data.Columns[0].Name);
        var jia = data.Rows.Single(r => (string)r[0]! == "甲");
        Assert.Equal(2d, jia[1]);
        Assert.Equal("张三、张三", jia[2]);
        Assert.Equal("", data.Rows.Single(r => (string)r[0]! == "乙")[2]);
    }

    [Fact]
    public void Unknown_join_alias_is_reported()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_alias",
            Name = "别名错误",
            SourceId = TestEnv.SourceId,
            Joins = { new TableJoin { SourceId = TestEnv.MapSourceId, Alias = "m", On = { new JoinField { Left = "ds_test.类别", Right = "m.类别" } } } },
            Columns = { new TableColumn { Name = "负责人", Kind = "field", Field = "x.负责人" } }
        };

        Assert.Contains("未知的数据源别名", Assert.Throws<InvalidOperationException>(() => Build(env, definition)).Message);
    }

    [Fact]
    public void Table_can_use_another_table_as_its_source()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_base", Name = "基础明细", SourceId = TestEnv.SourceId,
            Columns =
            {
                new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
                new TableColumn { Name = "类别", Kind = "field", Field = "类别" }
            }
        });
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_map", Name = "类别负责人", SourceId = TestEnv.MapSourceId,
            Columns =
            {
                new TableColumn { Name = "类别", Kind = "field", Field = "类别" },
                new TableColumn { Name = "负责人", Kind = "field", Field = "负责人" }
            }
        });

        var definition = new TableDefinition
        {
            Id = "tbl_over_table", Name = "表上再建表", SourceKind = "table", SourceId = "tbl_base",
            Joins =
            {
                new TableJoin
                {
                    Kind = "table", SourceId = "tbl_map", Alias = "m", Type = "left",
                    On = { new JoinField { Left = "tbl_base.类别", Right = "m.类别" } }
                }
            },
            Columns =
            {
                new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
                new TableColumn { Name = "负责人", Kind = "field", Field = "m.负责人" }
            }
        };

        var data = Build(env, definition);

        Assert.Equal(3, data.Rows.Count);
        Assert.Equal("张三", data.Rows[0][1]);
        Assert.Null(data.Rows[1][1]);   // B/乙 has no owner
        Assert.Empty(data.Warnings);
    }

    [Fact]
    public void Table_join_cycles_are_rejected()
    {
        using var env = new TestEnv();
        var first = new TableDefinition
        {
            Id = "tbl_cycle_a", Name = "环A", SourceKind = "table", SourceId = "tbl_cycle_b",
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        };
        var second = new TableDefinition
        {
            Id = "tbl_cycle_b", Name = "环B", SourceKind = "table", SourceId = "tbl_cycle_a",
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        };
        env.Store.Tables.Add(first);
        env.Store.Tables.Add(second);

        var error = Assert.Throws<InvalidOperationException>(() => Build(env, first));
        Assert.Contains("循环引用", error.Message);
    }

    [Fact]
    public void Duplicate_join_keys_are_reported_as_a_warning()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_dup", Name = "重复键", SourceId = TestEnv.SourceId,
            Joins =
            {
                new TableJoin
                {
                    SourceId = TestEnv.SourceId, Alias = "b", Type = "left",
                    On = { new JoinField { Left = "ds_test.类别", Right = "b.类别" } }
                }
            },
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "ds_test.名称" } }
        };

        var data = Build(env, definition);

        Assert.Contains(data.Warnings, w => w.Contains("不唯一"));
        Assert.Equal(5, data.Rows.Count);   // 甲(2×2) + 乙(1×1)
    }

    [Fact]
    public void Expression_column_computes_a_ratio()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_rate", Name = "合格率", SourceId = TestEnv.SourceId, GroupBy = "类别",
            Columns =
            {
                new TableColumn { Name = "合格数", Kind = "agg", Agg = "sum", Field = "数量" },
                new TableColumn { Name = "总数", Kind = "agg", Agg = "count" },
                new TableColumn
                {
                    Name = "合格率", Kind = "expression",
                    Expression = "[合格数] / ifnull([总数], 1)",
                    Format = "0.00%"
                }
            },
            OrderBy = "合格率",
            Descending = true
        };

        var data = Build(env, definition);

        // 甲: sum(数量)=4, count=2 -> 200%; 乙: 1/1 -> 100%
        Assert.Equal("类别", data.Columns[0].Name);
        Assert.Equal(4, data.Columns.Count);      // group column + 合格数 + 总数 + 合格率
        Assert.Equal(2, data.Rows.Count);
        var jia = data.Rows.Single(row => (string)row[0]! == "甲");
        Assert.Equal(2d, Convert.ToDouble(jia[3]));
        Assert.Equal("200.00%", TableFormatting.FormatCell(data, 3, jia[3]));
    }

    // ------------------------------------------------------------ summary row

    [Fact]
    public void Summary_row_is_appended_with_default_sums()
    {
        using var env = new TestEnv();
        var definition = Detail(
            new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
            new TableColumn { Name = "数量", Kind = "field", Field = "数量" });
        definition.SummaryRow = new TableSummaryRow { Label = "合计", LabelColumn = "名称" };

        var data = Build(env, definition);

        Assert.Equal(4, data.Rows.Count);           // 3 data rows + totals
        Assert.Equal(3, data.SummaryRowIndex);
        Assert.True(data.SummaryRowBold);
        Assert.Equal("合计", data.Rows[3][0]);
        Assert.Equal(6d, Convert.ToDouble(data.Rows[3][1]));
    }

    [Fact]
    public void Summary_row_can_be_placed_at_the_top()
    {
        using var env = new TestEnv();
        var definition = Detail(
            new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
            new TableColumn { Name = "数量", Kind = "field", Field = "数量" });
        definition.SummaryRow = new TableSummaryRow
        {
            Position = "top", Label = "总计", LabelColumn = "名称", Style = "normal"
        };

        var data = Build(env, definition);

        Assert.Equal(0, data.SummaryRowIndex);
        Assert.False(data.SummaryRowBold);
        Assert.Equal("总计", data.Rows[0][0]);
        Assert.Equal(6d, Convert.ToDouble(data.Rows[0][1]));
    }

    [Fact]
    public void Summary_row_is_not_limited_by_the_row_cap()
    {
        using var env = new TestEnv();
        var definition = Detail(new TableColumn { Name = "名称", Kind = "field", Field = "名称" });
        definition.Limit = 2;
        definition.SummaryRow = new TableSummaryRow { Label = "合计", LabelColumn = "名称" };

        var data = Build(env, definition);

        Assert.Equal(3, data.Rows.Count);           // 2 data rows + totals
        Assert.Equal(2, data.SummaryRowIndex);
        Assert.Equal("合计", data.Rows[2][0]);
    }

    [Fact]
    public void Summary_row_supports_aggregates_expressions_and_text()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_sum_group", Name = "分组汇总+合计", SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            Columns =
            {
                new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" },
                new TableColumn { Name = "名单", Kind = "agg", Agg = "concat", Field = "名称" }
            },
            SummaryRow = new TableSummaryRow
            {
                Label = "合计", LabelColumn = "类别",
                Columns =
                {
                    new SummaryColumn { Name = "送检数", Expression = "SUM(\"送检数\")" },
                    new SummaryColumn { Name = "名单", Text = "—" }
                }
            }
        };

        var data = Build(env, definition);

        Assert.Equal(3, data.Rows.Count);                       // 甲、乙 + totals
        var summary = data.Rows[2];
        Assert.Equal("合计", summary[0]);
        Assert.Equal(3d, Convert.ToDouble(summary[1]));
        Assert.Equal("—", Convert.ToString(summary[2]));
    }

    [Fact]
    public void Summary_row_is_skipped_for_empty_results()
    {
        using var env = new TestEnv();
        var definition = Detail(new TableColumn { Name = "名称", Kind = "field", Field = "名称" });
        definition.Filters.Add(new FilterDefinition { Field = "名称", Operator = "=", Value = "没有这个" });
        definition.SummaryRow = new TableSummaryRow { Label = "合计", LabelColumn = "名称" };

        var data = Build(env, definition);

        Assert.Empty(data.Rows);
        Assert.Equal(-1, data.SummaryRowIndex);
    }

    [Fact]
    public void Summary_row_reports_unknown_columns()
    {
        using var env = new TestEnv();
        var definition = Detail(new TableColumn { Name = "数量", Kind = "field", Field = "数量" });
        definition.SummaryRow = new TableSummaryRow
        {
            Label = "合计", LabelColumn = "数量",
            Columns = { new SummaryColumn { Name = "不存在", Agg = "sum" } }
        };

        var data = Build(env, definition);

        Assert.Contains(data.Warnings, w => w.Contains("不在表格结果中"));
    }

    [Fact]
    public void Summary_row_recomputes_expression_columns_instead_of_summing_them()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_rate_sum", Name = "合格率+汇总", SourceId = TestEnv.SourceId, GroupBy = "类别",
            Columns =
            {
                new TableColumn { Name = "合格数", Kind = "agg", Agg = "sum", Field = "数量" },
                new TableColumn { Name = "总数", Kind = "agg", Agg = "count" },
                new TableColumn
                {
                    Name = "合格率", Kind = "expression",
                    Expression = "[合格数] / ifnull([总数], 1)",
                    Format = "0.00%"
                }
            },
            SummaryRow = new TableSummaryRow { Label = "合计", LabelColumn = "类别" }
        };

        var data = Build(env, definition);

        var summary = data.Rows[^1];
        Assert.Equal("合计", summary[0]);
        Assert.Equal(6d, Convert.ToDouble(summary[1]));            // 1+3 + 2
        Assert.Equal(3d, Convert.ToDouble(summary[2]));            // 2 + 1
        Assert.Equal(6d / 3d, Convert.ToDouble(summary[3]), 6);    // 合计的比率，不是 4/2 + 2/1 = 4
    }

    [Fact]
    public void Summary_row_recomputes_expressions_that_reference_other_expressions()
    {
        using var env = new TestEnv();
        var definition = Detail(
            new TableColumn { Name = "数量", Kind = "field", Field = "数量" },
            new TableColumn { Name = "翻倍", Kind = "expression", Expression = "[数量] * 2" },
            new TableColumn { Name = "翻倍加一", Kind = "expression", Expression = "[翻倍] + 1" });
        definition.SummaryRow = new TableSummaryRow { Label = "合计", LabelColumn = "数量" };

        var data = Build(env, definition);

        var summary = data.Rows[^1];
        Assert.Equal(12d, Convert.ToDouble(summary[1]));   // 6 * 2
        Assert.Equal(13d, Convert.ToDouble(summary[2]));   // 12 + 1（而不是 3 行之和 15）
    }

    [Fact]
    public void Summary_row_expression_that_cannot_be_computed_gets_a_warning()
    {
        using var env = new TestEnv();
        var definition = Detail(
            new TableColumn { Name = "数量", Kind = "field", Field = "数量" },
            new TableColumn { Name = "倒数", Kind = "expression", Expression = "1 / ([数量] - 6)" });
        definition.SummaryRow = new TableSummaryRow { Label = "合计", LabelColumn = "数量" };

        var data = Build(env, definition);

        Assert.Contains(data.Warnings, warning => warning.Contains("无法重算"));
        Assert.Null(data.Rows[^1][1]);
    }

    [Fact]
    public void Summary_row_still_honours_an_explicit_cell_config()
    {
        using var env = new TestEnv();
        var definition = Detail(
            new TableColumn { Name = "数量", Kind = "field", Field = "数量" },
            new TableColumn { Name = "占比", Kind = "expression", Expression = "[数量] / 6" });
        definition.SummaryRow = new TableSummaryRow
        {
            Label = "合计", LabelColumn = "数量",
            Columns = { new SummaryColumn { Name = "占比", Text = "—" } }
        };

        var data = Build(env, definition);

        Assert.Equal("—", data.Rows[^1][1]);
    }

    // ------------------------------------------------------------ raw SQL

    [Fact]
    public void Sql_table_uses_the_query_schema()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_sql",
            Name = "SQL 表",
            SourceIds = { TestEnv.SourceId },
            Sql = "SELECT 名称, 数量 FROM \"ds_test\"",
            OrderBy = "数量",
            Descending = true,
            Limit = 2
        };

        var data = Build(env, definition);

        Assert.Equal(new[] { "名称", "数量" }, data.Columns.Select(c => c.Name));
        Assert.Equal(new[] { "Text", "Number" }, data.Columns.Select(c => c.Type));
        Assert.Equal(2, data.Rows.Count);
        Assert.Equal("C", data.Rows[0][0]);
        Assert.Equal(3d, data.Rows[0][1]);
    }

    [Fact]
    public void Sql_table_select_star_hides_internal_row()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_sql_star",
            Name = "SQL 全列",
            SourceIds = { TestEnv.SourceId },
            Sql = "SELECT * FROM \"ds_test\""
        };

        var data = Build(env, definition);

        Assert.DoesNotContain(data.Columns, c => string.Equals(c.Name, DuckDbSession.RowColumn, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(data.Columns, c => c.Name == "名称");
        Assert.Equal(3, data.Rows.Count);
    }

    [Fact]
    public void Sql_table_applies_column_format_overrides()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_sql_fmt",
            Name = "SQL 格式",
            SourceIds = { TestEnv.SourceId },
            Sql = "SELECT 名称, 数量 FROM \"ds_test\"",
            Columns = { new TableColumn { Name = "数量", Format = "0.00" } }
        };

        var data = Build(env, definition);

        Assert.Equal("0.00", data.Columns[1].Format);
        Assert.Null(data.Columns[0].Format);
    }

    [Fact]
    public void Sql_table_expands_parameters()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_sql_p",
            Name = "SQL 参数",
            SourceIds = { TestEnv.SourceId },
            Sql = "SELECT 名称 FROM \"ds_test\" WHERE 数量 >= {{p:min}}"
        };

        var data = Build(env, definition, new Dictionary<string, string> { ["min"] = "2" });

        Assert.Equal(new[] { "B", "C" }, data.Rows.Select(r => r[0]));
    }

    [Fact]
    public void Sql_table_can_join_sources_in_the_query()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_sql_join",
            Name = "SQL 关联",
            SourceIds = { TestEnv.SourceId, TestEnv.MapSourceId },
            Sql = "SELECT t.名称, m.负责人 FROM \"ds_test\" AS t JOIN \"ds_map\" AS m ON t.类别 = m.类别"
        };

        var data = Build(env, definition);

        Assert.Equal(2, data.Rows.Count);
        Assert.All(data.Rows, row => Assert.Equal("张三", row[1]));
    }

    [Fact]
    public void Sql_table_rejects_non_select_sql()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_sql_bad",
            Name = "坏 SQL",
            SourceIds = { TestEnv.SourceId },
            Sql = "DROP TABLE \"ds_test\""
        };

        Assert.Contains("SELECT", Assert.Throws<InvalidOperationException>(() => Build(env, definition)).Message);
    }

    [Fact]
    public void Sql_table_requires_sources()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition { Id = "tbl_sql_nosrc", Name = "无源", Sql = "SELECT 1" };

        Assert.Contains("数据源", Assert.Throws<InvalidOperationException>(() => Build(env, definition)).Message);
    }

    [Fact]
    public void Rejects_a_group_field_that_collides_with_a_column_name()
    {
        using var env = new TestEnv();
        var definition = Grouped(new TableColumn { Name = "类别", Kind = "agg", Agg = "count" });

        Assert.Contains("重复", Assert.Throws<InvalidOperationException>(() => Build(env, definition)).Message);
    }

    [Fact]
    public void Optional_parameter_filter_is_skipped_when_empty()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_table_category", Name = "category", Project = "默认项目", Type = "text", Optional = true
        });
        var definition = new TableDefinition
        {
            Id = "tbl_optional_filter",
            Name = "可选筛选",
            SourceId = TestEnv.SourceId,
            Filters = { new FilterDefinition { Field = "类别", Operator = "=", Value = "{{p:category}}" } },
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        };

        using var db = new DuckDbSession();
        var engine = new TableEngine(env.Store, new XlsxService(env.Files));

        Assert.Equal(3, engine.Build(definition, db, null).Rows.Count);
        Assert.Equal(2, engine.Build(definition, db,
            new Dictionary<string, string> { ["category"] = "甲" }).Rows.Count);
    }

    [Fact]
    public void Expression_columns_can_reference_joined_fields_by_alias()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_expr_alias",
            Name = "表达式别名",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            Columns =
            {
                new TableColumn { Name = "数量", Kind = "agg", Agg = "sum", Field = "数量" },
                new TableColumn { Name = "半量", Kind = "expression", Expression = "ds_test.数量 / 2" },
                new TableColumn { Name = "半量2", Kind = "expression", Expression = "[ds_test.数量] / 2" }
            }
        };

        var data = Build(env, definition);

        Assert.Equal(2, data.Rows.Count);
        foreach (var row in data.Rows)
        {
            var total = Convert.ToDouble(row[1]);
            Assert.Equal(total / 2, Convert.ToDouble(row[2]));
            Assert.Equal(total / 2, Convert.ToDouble(row[3]));
        }
    }

    [Fact]
    public void Summary_row_recomputes_expression_columns_with_alias_references()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_expr_alias_sum",
            Name = "别名汇总",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            Columns =
            {
                new TableColumn { Name = "数量", Kind = "agg", Agg = "sum", Field = "数量" },
                new TableColumn { Name = "半量", Kind = "expression", Expression = "ds_test.数量 / 2" }
            },
            SummaryRow = new TableSummaryRow { Label = "总计", Position = "top" }
        };

        var data = Build(env, definition);

        var summary = data.Rows[0];
        Assert.Equal("总计", Convert.ToString(summary[0]));
        Assert.Equal(Convert.ToDouble(summary[1]) / 2, Convert.ToDouble(summary[2]));
    }

    [Fact]
    public void Expression_columns_can_read_a_joined_field_with_the_same_name_as_the_column()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_prev_count",
            Name = "上期",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            Columns = { new TableColumn { Name = "条数", Kind = "agg", Agg = "count" } }
        });

        var definition = new TableDefinition
        {
            Id = "tbl_self_leaf",
            Name = "同名引用",
            SourceId = TestEnv.SourceId,
            GroupBy = "ds_test.类别",
            Joins =
            {
                new TableJoin
                {
                    Kind = "table", SourceId = "tbl_prev_count", Alias = "prev", Type = "left",
                    On = { new JoinField { Left = "ds_test.类别", Right = "prev.类别" } }
                }
            },
            Columns =
            {
                new TableColumn { Name = "数量", Kind = "agg", Agg = "sum", Field = "数量" },
                new TableColumn { Name = "条数", Kind = "expression", Expression = "prev.条数 + 1" }
            },
            SummaryRow = new TableSummaryRow { Label = "总计", Position = "top" }
        };

        var data = Build(env, definition);

        // 顶部汇总行 + 分组：甲 2 行、乙 1 行
        Assert.Equal(3, data.Rows.Count);
        Assert.Equal("总计", Convert.ToString(data.Rows[0][0]));
        Assert.Equal(4d, Convert.ToDouble(data.Rows[0][2]));   // (2 + 1) + 1

        var byCategory = data.Rows.Skip(1)
            .ToDictionary(row => Convert.ToString(row[0]) ?? "", row => row);
        Assert.Equal(3d, Convert.ToDouble(byCategory["甲"][2]));
        Assert.Equal(2d, Convert.ToDouble(byCategory["乙"][2]));
    }

    [Fact]
    public void Summary_expression_failure_reports_the_expression_and_error_chain()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_summary_error",
            Name = "汇总错误",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            Columns =
            {
                new TableColumn { Name = "数量", Kind = "agg", Agg = "sum", Field = "数量" },
                new TableColumn { Name = "循环", Kind = "expression", Expression = "[循环] + 1" }
            },
            SummaryRow = new TableSummaryRow { Label = "总计", Position = "top" }
        };

        var data = Build(env, definition);

        var warning = Assert.Single(data.Warnings.Where(item => item.Contains("汇总行")));
        Assert.Contains("列「循环」", warning);
        Assert.Contains("表达式：[循环] + 1", warning);
        Assert.Contains("循环引用", warning);
        Assert.Contains("循环 → 循环", warning);
        Assert.Contains("InvalidOperationException", warning);
    }

    [Fact]
    public void DescribeError_keeps_the_inner_exception_chain()
    {
        var error = new InvalidOperationException("outer", new FormatException("inner"));

        Assert.Equal("InvalidOperationException: outer ← FormatException: inner",
            TableEngine.DescribeError(error));
    }

    [Fact]
    public void Two_summary_tables_can_share_one_duckdb_session()
    {
        using var env = new TestEnv();
        var engine = new TableEngine(env.Store, new XlsxService(env.Files));

        var byQuantity = new TableDefinition
        {
            Id = "tbl_sum_a", Name = "汇总A", SourceId = TestEnv.SourceId, GroupBy = "类别",
            Columns = { new TableColumn { Name = "数量", Kind = "agg", Agg = "sum", Field = "数量" } },
            SummaryRow = new TableSummaryRow { Label = "总计", Position = "top" }
        };
        var byCount = new TableDefinition
        {
            Id = "tbl_sum_b", Name = "汇总B", SourceId = TestEnv.SourceId, GroupBy = "类别",
            Columns = { new TableColumn { Name = "条数", Kind = "agg", Agg = "count" } },
            SummaryRow = new TableSummaryRow { Label = "总计", Position = "top" }
        };

        using var db = new DuckDbSession();
        var first = engine.Build(byQuantity, db, null);
        var second = engine.Build(byCount, db, null);

        // 数量：1 + 3 + 2（甲 1/3，乙 2）；条数：3 行
        Assert.Equal(6d, Convert.ToDouble(first.Rows[0][1]));
        Assert.Equal(3d, Convert.ToDouble(second.Rows[0][1]));
    }

    [Fact]
    public void Detail_table_with_joined_summary_and_expression_total_works()
    {
        using var env = new TestEnv();

        // 基础（按类别分组）与另两张来源，模拟「周被动2」的三表结构。
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_bd", Name = "被动", SourceId = TestEnv.SourceId, GroupBy = "类别",
            Columns = { new TableColumn { Name = "周被动", Kind = "agg", Agg = "count" } }
        });
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_p", Name = "剔除前", SourceIds = { TestEnv.SourceId },
            Sql = "select \"类别\" as 公司, count(*) as 原周网格 from \"ds_test\" group by \"类别\""
        });
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_wg", Name = "网格", SourceId = TestEnv.SourceId, GroupBy = "类别",
            Columns = { new TableColumn { Name = "周网格", Kind = "agg", Agg = "count" } }
        });

        var detail = new TableDefinition
        {
            Id = "tbl_zbd_like", Name = "周被动2", SourceId = "tbl_bd", SourceKind = "table",
            Joins =
            {
                new TableJoin { Kind = "table", SourceId = "tbl_p", Alias = "tbl_p", Type = "left",
                    On = { new JoinField { Left = "tbl_bd.类别", Right = "tbl_p.公司" } } },
                new TableJoin { Kind = "table", SourceId = "tbl_wg", Alias = "tbl_wg", Type = "left",
                    On = { new JoinField { Left = "tbl_bd.类别", Right = "tbl_wg.类别" } } }
            },
            Columns =
            {
                new TableColumn { Name = "公司", Kind = "field", Field = "tbl_bd.类别" },
                new TableColumn { Name = "原周被动", Kind = "field", Field = "周被动" },
                new TableColumn { Name = "原周网格", Kind = "field", Field = "原周网格" },
                new TableColumn { Name = "周网格", Kind = "field", Field = "周网格" },
                new TableColumn { Name = "周被动新", Kind = "expression", Expression = "原周被动-原周网格+周网格" }
            },
            SummaryRow = new TableSummaryRow { Label = "合计", Position = "bottom", LabelColumn = "公司" }
        };

        using var db = new DuckDbSession();
        var engine = new TableEngine(env.Store, new XlsxService(env.Files));

        var first = engine.Build(detail, db, null);
        Assert.NotNull(first.SummaryRowIndex);
        Assert.Empty(first.Warnings.Where(warning => warning.Contains("汇总行")));

        // 同一会话再构建一次（看板里多张卡片）：临时表不能互相污染。
        var second = engine.Build(detail, db, null);
        Assert.True(second.SummaryRowIndex >= 0);
    }
}
