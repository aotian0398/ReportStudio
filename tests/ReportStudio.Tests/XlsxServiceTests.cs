using ClosedXML.Excel;
using ReportStudio.Data;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

public class XlsxServiceTests
{
    [Fact]
    public void Reads_headers_types_and_stops_at_total_row()
    {
        using var env = new TestEnv();
        var xlsx = new XlsxService(env.Files);
        var source = env.Store.DataSources.Single(d => d.Id == TestEnv.SourceId);

        var table = xlsx.Read(source);

        Assert.Equal(new[] { "名称", "类别", "数量", "日期" }, table.Columns.Select(c => c.Name));
        Assert.Equal(new[] { "Text", "Text", "Number", "Date" }, table.Columns.Select(c => c.Type));
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(6d, table.Rows.Sum(r => (double)r[2]!));
        Assert.Contains(table.Warnings, w => w.Contains("合计"));
    }

    [Fact]
    public void Flattens_multi_row_headers_and_fills_merged_cells()
    {
        using var env = new TestEnv();
        var path = env.PathOf("advanced.xlsx");

        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("数据");
            // Multi-row header, flattened with "·".
            ws.Cell(1, 1).Value = "基本信息";
            ws.Cell(1, 2).Value = "基本信息";
            ws.Cell(1, 3).Value = "指标";
            ws.Cell(2, 1).Value = "名称";
            ws.Cell(2, 2).Value = "类别";
            ws.Cell(2, 3).Value = "数量";

            ws.Cell(3, 1).Value = "X";
            ws.Cell(3, 2).Value = "甲";
            ws.Cell(3, 3).Value = 10;
            ws.Cell(4, 1).Value = "Y";
            // Vertically merged category value, filled down into row 4 on read.
            ws.Range(3, 2, 4, 2).Merge();
            ws.Cell(4, 3).Value = 20;
            wb.SaveAs(path);
        }

        var source = new DataSourceDefinition
        {
            Id = "ds_multi",
            Name = "多级表头",
            FilePath = "advanced.xlsx",
            Sheet = "数据",
            HeaderRow = 1,
            HeaderRowCount = 2,
            ForwardFillMerged = true
        };

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(new[] { "基本信息·名称", "基本信息·类别", "指标·数量" }, table.Columns.Select(c => c.Name));
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal("Y", table.Rows[1][0]);
        Assert.Equal("甲", table.Rows[1][1]);
        Assert.Equal(20d, table.Rows[1][2]);
    }

    [Fact]
    public void Type_overrides_win_over_inference()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_text",
            Name = "文本数量",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            HeaderRow = 1,
            TypeOverrides = new Dictionary<string, string> { ["数量"] = "Text" }
        };

        var table = new XlsxService(env.Files).Read(source);
        var column = table.IndexOf("数量");

        Assert.Equal("Text", table.Columns[column].Type);
        Assert.Equal("3", table.Rows[2][column]);
    }

    [Fact]
    public void Preview_limits_rows_but_reports_total()
    {
        using var env = new TestEnv();
        var xlsx = new XlsxService(env.Files);
        var source = env.Store.DataSources.Single(d => d.Id == TestEnv.SourceId);

        var preview = xlsx.Preview(source, limit: 2);

        Assert.Equal(3, preview.TotalRows);
        Assert.Equal(2, preview.Rows.Count);
        Assert.Equal("A", preview.Rows[0][0]);
    }

    [Fact]
    public void Custom_sql_does_not_leak_internal_row_column()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_custom",
            Name = "自定义 SQL",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            HeaderRow = 1,
            CustomSql = "select * from __raw"
        };

        var table = new XlsxService(env.Files).Read(source);

        Assert.DoesNotContain(table.Columns, c => string.Equals(c.Name, DuckDbSession.RowColumn, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(new[] { "名称", "类别", "数量", "日期" }, table.Columns.Select(c => c.Name));
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal("A", table.Rows[0][0]);
    }

    [Fact]
    public void Row_filter_sql_does_not_leak_internal_row_column()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_filtered",
            Name = "行筛选 SQL",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            HeaderRow = 1,
            RowFilterSql = "\"数量\" >= 2"
        };

        var table = new XlsxService(env.Files).Read(source);

        Assert.DoesNotContain(table.Columns, c => string.Equals(c.Name, DuckDbSession.RowColumn, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal("B", table.Rows[0][0]);
    }

    [Fact]
    public void Inspect_lists_sheets()
    {
        using var env = new TestEnv();
        var info = new XlsxService(env.Files).Inspect(env.WorkbookPath);
        Assert.Contains("明细", info.Sheets);
    }

    // ------------------------------------------------------------ merged files

    [Fact]
    public void Merges_multiple_excel_files_in_order()
    {
        using var env = new TestEnv();
        var first = env.PathOf("merge-1.xlsx");
        var second = env.PathOf("merge-2.xlsx");
        WriteBook(first, new[] { "名称", "类别", "数量" }, new object?[] { "A", "甲", 1d }, new object?[] { "B", "乙", 2d });
        WriteBook(second, new[] { "名称", "类别", "数量" }, new object?[] { "C", "甲", 3d });

        var source = Source("明细", first, second);
        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(new[] { "名称", "类别", "数量" }, table.Columns.Select(c => c.Name));
        Assert.Equal(new[] { "A", "B", "C" }, table.Rows.Select(r => r[0]));
        Assert.Equal(6d, table.Rows.Sum(r => (double)r[2]!));
        Assert.DoesNotContain(table.Warnings, w => w.Contains("缺少列") || w.Contains("不一致"));
    }

    [Fact]
    public void Merge_aligns_columns_by_name()
    {
        using var env = new TestEnv();
        var first = env.PathOf("merge-order-1.xlsx");
        var second = env.PathOf("merge-order-2.xlsx");
        WriteBook(first, new[] { "名称", "数量" }, new object?[] { "A", 1d });
        WriteBook(second, new[] { "数量", "名称" }, new object?[] { 4d, "D" });

        var table = new XlsxService(env.Files).Read(Source("明细", first, second));

        Assert.Equal(new[] { "名称", "数量" }, table.Columns.Select(c => c.Name));
        Assert.Equal("D", table.Rows[1][0]);
        Assert.Equal(4d, table.Rows[1][1]);
    }

    [Fact]
    public void Merge_warns_about_missing_columns()
    {
        using var env = new TestEnv();
        var first = env.PathOf("merge-miss-1.xlsx");
        var second = env.PathOf("merge-miss-2.xlsx");
        WriteBook(first, new[] { "名称", "数量" }, new object?[] { "A", 1d });
        WriteBook(second, new[] { "名称" }, new object?[] { "B" });

        var table = new XlsxService(env.Files).Read(Source("明细", first, second));

        Assert.Equal(2, table.Rows.Count);
        Assert.Null(table.Rows[1][1]);
        Assert.Contains(table.Warnings, w => w.Contains("缺少列") && w.Contains("数量"));
        Assert.Contains(table.Warnings, w => w.Contains("merge-miss-2.xlsx"));
    }

    [Fact]
    public void Merge_falls_back_to_text_when_types_differ()
    {
        using var env = new TestEnv();
        var first = env.PathOf("merge-type-1.xlsx");
        var second = env.PathOf("merge-type-2.xlsx");
        WriteBook(first, new[] { "名称", "数量" }, new object?[] { "A", 1d });
        WriteBook(second, new[] { "名称", "数量" }, new object?[] { "B", "n/a" });

        var table = new XlsxService(env.Files).Read(Source("明细", first, second));

        Assert.Equal("Text", table.Columns[1].Type);
        Assert.Contains(table.Warnings, w => w.Contains("类型不一致") && w.Contains("数量"));
        Assert.Equal("n/a", table.Rows[1][1]);
    }

    [Fact]
    public void Merge_can_add_a_source_file_column()
    {
        using var env = new TestEnv();
        var first = env.PathOf("merge-src-1.xlsx");
        var second = env.PathOf("merge-src-2.xlsx");
        WriteBook(first, new[] { "名称" }, new object?[] { "A" });
        WriteBook(second, new[] { "名称" }, new object?[] { "B" });

        var source = Source("明细", first, second);
        source.SourceFileNameColumn = "来源文件";
        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal("来源文件", table.Columns[^1].Name);
        Assert.Equal("merge-src-1.xlsx", table.Rows[0][^1]);
        Assert.Equal("merge-src-2.xlsx", table.Rows[1][^1]);
    }

    [Fact]
    public void Merge_rejects_a_source_column_that_collides()
    {
        using var env = new TestEnv();
        var first = env.PathOf("merge-dup-1.xlsx");
        var second = env.PathOf("merge-dup-2.xlsx");
        WriteBook(first, new[] { "名称" }, new object?[] { "A" });
        WriteBook(second, new[] { "名称" }, new object?[] { "B" });

        var source = Source("明细", first, second);
        source.SourceFileNameColumn = "名称";

        Assert.Throws<InvalidOperationException>(() => new XlsxService(env.Files).Read(source));
    }

    // ------------------------------------------------------------ helpers

    [Fact]
    public void Totals_row_above_the_data_is_skipped_instead_of_stopping()
    {
        using var env = new TestEnv();
        var path = env.PathOf("total-top.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("明细");
            ws.Cell(1, 1).Value = "名称";
            ws.Cell(1, 2).Value = "数量";
            ws.Cell(2, 1).Value = "总计";
            ws.Cell(2, 2).Value = 6;
            ws.Cell(3, 1).Value = "A";
            ws.Cell(3, 2).Value = 1;
            ws.Cell(4, 1).Value = "B";
            ws.Cell(4, 2).Value = 5;
            wb.SaveAs(path);
        }

        var table = new XlsxService(env.Files).Read(Source("明细", path));

        Assert.Equal(2, table.Rows.Count);                 // 不能因为首行是合计行就读成 0 行
        Assert.Equal("A", Convert.ToString(table.Rows[0][0]));
        Assert.Contains(table.Warnings, warning => warning.Contains("合计行") && warning.Contains("跳过"));
    }

    [Fact]
    public void A_sheet_with_only_a_totals_row_keeps_it_as_data()
    {
        using var env = new TestEnv();
        var path = env.PathOf("total-only.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("明细");
            ws.Cell(1, 1).Value = "名称";
            ws.Cell(1, 2).Value = "数量";
            ws.Cell(2, 1).Value = "合计";
            ws.Cell(2, 2).Value = 6;
            wb.SaveAs(path);
        }

        var table = new XlsxService(env.Files).Read(Source("明细", path));

        var row = Assert.Single(table.Rows);
        Assert.Equal("合计", Convert.ToString(row[0]));
        Assert.Contains(table.Warnings, warning => warning.Contains("保留"));
    }

    [Fact]
    public void Data_start_row_can_skip_a_leading_totals_row()
    {
        using var env = new TestEnv();
        var path = env.PathOf("total-start.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("明细");
            ws.Cell(1, 1).Value = "名称";
            ws.Cell(1, 2).Value = "数量";
            ws.Cell(2, 1).Value = "总计";
            ws.Cell(2, 2).Value = 6;
            ws.Cell(3, 1).Value = "A";
            ws.Cell(3, 2).Value = 1;
            wb.SaveAs(path);
        }

        var source = Source("明细", path);
        source.DataStartRow = 3;

        var table = new XlsxService(env.Files).Read(source);

        var row = Assert.Single(table.Rows);
        Assert.Equal("A", Convert.ToString(row[0]));
        Assert.DoesNotContain(table.Warnings, warning => warning.Contains("合计行"));
    }

    // ------------------------------------------------------------ parameterized reads

    [Fact]
    public void Custom_sql_can_use_parameters_and_the_cache_follows_them()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_param",
            Name = "参数化数据源",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            CustomSql = "SELECT * FROM __raw WHERE \"类别\" = {{p:category}}"
        };
        var xlsx = new XlsxService(env.Files);

        var jia = xlsx.Read(source, new Dictionary<string, string> { ["category"] = "甲" });
        Assert.Equal(2, jia.Rows.Count);

        // Same file + same definition, different parameters: must not reuse the cached table.
        var yi = xlsx.Read(source, new Dictionary<string, string> { ["category"] = "乙" });
        var row = Assert.Single(yi.Rows);
        Assert.Equal("B", Convert.ToString(row[0]));
    }

    [Fact]
    public void Row_filters_and_where_fragments_can_use_parameters()
    {
        using var env = new TestEnv();
        var filters = new DataSourceDefinition
        {
            Id = "ds_param_filters",
            Name = "参数化筛选",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            Filters = { new FilterDefinition { Field = "类别", Operator = "=", Value = "{{p:category}}" } }
        };
        var xlsx = new XlsxService(env.Files);

        var table = xlsx.Read(filters, new Dictionary<string, string> { ["category"] = "甲" });
        Assert.Equal(2, table.Rows.Count);

        var whereSql = new DataSourceDefinition
        {
            Id = "ds_param_where",
            Name = "参数化 WHERE",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            RowFilterSql = "\"数量\" >= {{p:min}}"
        };
        var filtered = xlsx.Read(whereSql, new Dictionary<string, string> { ["min"] = "2" });
        Assert.Equal(2, filtered.Rows.Count);
    }

    [Fact]
    public void Computed_columns_can_use_parameters()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_param_cc",
            Name = "参数化计算列",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            ComputedColumns = { new ComputedColumn { Name = "标签", Expression = "{{p:label}} || '-' || \"类别\"" } }
        };

        var table = new XlsxService(env.Files).Read(source,
            new Dictionary<string, string> { ["label"] = "十月" });

        Assert.Equal("十月-甲", Convert.ToString(table.Rows[0][^1]));
    }

    [Fact]
    public void Typed_parameter_values_are_validated_when_reading()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_min", Name = "min", Project = "默认项目", Type = "number", DefaultValue = "2"
        });
        var source = new DataSourceDefinition
        {
            Id = "ds_typed_param",
            Name = "数值参数",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            RowFilterSql = "\"数量\" >= {{p:min}}"
        };
        var xlsx = new XlsxService(env.Files, env.Store);

        Assert.Equal(2, xlsx.Read(source, new Dictionary<string, string> { ["min"] = "2" }).Rows.Count);
        var error = Assert.Throws<InvalidOperationException>(() =>
            xlsx.Read(source, new Dictionary<string, string> { ["min"] = "abc" }));
        Assert.Contains("需要数值", error.Message);
    }

    [Fact]
    public void Parameter_defaults_are_used_when_no_value_is_supplied()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_category", Name = "category", Project = "默认项目", Type = "text", DefaultValue = "甲"
        });
        var source = new DataSourceDefinition
        {
            Id = "ds_param_default",
            Name = "参数默认值",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            RowFilterSql = "\"类别\" = '{{p:category}}'"
        };

        var table = new XlsxService(env.Files, env.Store).Read(source);

        Assert.Equal(2, table.Rows.Count);
        Assert.All(table.Rows, row => Assert.Equal("甲", Convert.ToString(row[1])));
    }

    [Fact]
    public void Missing_parameter_is_reported()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_param_missing",
            Name = "缺参数",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            CustomSql = "SELECT * FROM __raw WHERE \"类别\" = {{p:category}}"
        };

        var error = Assert.Throws<InvalidOperationException>(() => new XlsxService(env.Files).Read(source));
        Assert.Contains("模板参数未提供", error.Message);
    }

    [Fact]
    public void Type_overrides_accept_loose_casing_and_convert_values()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_type_overrides",
            Name = "列类型",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            // 数量 would be inferred as Number — override it to Text to prove overrides win.
            TypeOverrides = new Dictionary<string, string> { ["数量"] = "text", ["日期"] = "date" }
        };

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal("Text", table.Columns[table.IndexOf("数量")].Type);
        Assert.IsType<string>(table.Rows[0][table.IndexOf("数量")]);
        Assert.Equal("Date", table.Columns[table.IndexOf("日期")].Type);
        Assert.IsType<DateTime>(table.Rows[0][table.IndexOf("日期")]);
    }

    [Fact]
    public void Time_and_timestamp_overrides_convert_values()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_time_types",
            Name = "时间类型",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            TypeOverrides = new Dictionary<string, string> { ["日期"] = "timestamp", ["名称"] = "time" }
        };

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal("Timestamp", table.Columns[table.IndexOf("日期")].Type);
        Assert.IsType<DateTime>(table.Rows[0][table.IndexOf("日期")]);

        // 名称 holds text, so forcing Time leaves the cell empty but sets the column type.
        Assert.Equal("Time", table.Columns[table.IndexOf("名称")].Type);
        Assert.Null(table.Rows[0][table.IndexOf("名称")]);
    }

    [Fact]
    public void Inline_columns_support_time_and_timestamp()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_inline_time",
            Name = "手填时间",
            Type = "inline",
            InlineColumns =
            {
                new InlineColumn { Name = "开始", Type = "time" },
                new InlineColumn { Name = "发生时间", Type = "timestamp" }
            },
            InlineRows = { new List<string?> { "09:30:00", "2026-10-05 13:20:00" } }
        };

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal("Time", table.Columns[0].Type);
        Assert.Equal(TimeSpan.Parse("09:30:00"), table.Rows[0][0]);
        Assert.Equal("Timestamp", table.Columns[1].Type);
        Assert.Equal(new DateTime(2026, 10, 5, 13, 20, 0), table.Rows[0][1]);
    }

    [Fact]
    public void Preview_keeps_the_time_part_of_a_timestamp()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_preview_stamp",
            Name = "时间戳预览",
            Type = "inline",
            InlineColumns = { new InlineColumn { Name = "登记时间", Type = "timestamp" } },
            InlineRows = { new List<string?> { "2026-10-05 13:20:00" } }
        };

        var info = new XlsxService(env.Files).Preview(source, 5);

        Assert.Equal("Timestamp", info.Columns[0].Type);
        Assert.Equal("2026-10-05 13:20:00", info.Rows[0][0]);
    }

    [Fact]
    public void Preview_formats_time_values_without_a_date()
    {
        Assert.Equal("09:30:00", XlsxService.ToJsonValue(new TimeSpan(9, 30, 0)));
        Assert.Equal("2026-10-05", XlsxService.ToJsonValue(new DateTime(2026, 10, 5)));
        Assert.Equal("2026-10-05 13:20:00", XlsxService.ToJsonValue(new DateTime(2026, 10, 5, 13, 20, 0)));
    }

    [Fact]
    public void Reading_columns_without_computed_columns_succeeds()
    {
        using var env = new TestEnv();
        var broken = new DataSourceDefinition
        {
            Id = "ds_broken_computed",
            Name = "坏计算列",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            // References a column that does not exist, so a full read fails.
            ComputedColumns = { new ComputedColumn { Name = "坏列", Expression = "\"不存在\" + 1" } }
        };
        var xlsx = new XlsxService(env.Files);

        Assert.ThrowsAny<Exception>(() => xlsx.Preview(broken, 5));

        // 读取列 sends the draft without computed columns — raw columns must still be readable.
        broken.ComputedColumns.Clear();
        var preview = xlsx.Preview(broken, 5);
        Assert.Equal(new[] { "名称", "类别", "数量", "日期" }, preview.Columns.Select(c => c.Name));
    }

    [Fact]
    public void Row_filters_using_an_empty_optional_parameter_are_skipped()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_filter_category", Name = "category", Project = "默认项目", Type = "text", Optional = true
        });
        var source = new DataSourceDefinition
        {
            Id = "ds_optional_filter",
            Name = "可选行筛选",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            Filters = { new FilterDefinition { Field = "类别", Operator = "=", Value = "{{p:category}}" } }
        };
        var xlsx = new XlsxService(env.Files, env.Store);

        // 全部：条件被跳过，返回所有行
        Assert.Equal(3, xlsx.Read(source).Rows.Count);

        // 选了值：正常过滤
        var filtered = xlsx.Read(source, new Dictionary<string, string> { ["category"] = "甲" });
        Assert.Equal(2, filtered.Rows.Count);
    }

    private static DataSourceDefinition Source(string sheet, params string[] files) => new()
    {
        Id = "ds_merge",
        Name = "合并数据",
        FilePath = files[0],
        ExtraFiles = files.Skip(1).ToList(),
        Sheet = sheet,
        HeaderRow = 1
    };

    private static void WriteBook(string path, string[] headers, params object?[][] rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("明细");
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++)
                SetCell(ws.Cell(r + 2, c + 1), rows[r][c]);
        wb.SaveAs(path);
    }

    // ------------------------------------------------------------ custom SQL scripts

    [Fact]
    public void Custom_sql_script_runs_multiple_statements()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_script",
            Name = "脚本数据源",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            CustomSql = """
                CREATE TEMP TABLE keep AS SELECT "名称", "数量" FROM __raw WHERE "数量" >= 2;
                SELECT "名称", "数量" FROM keep ORDER BY "名称"
                """
        };

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(new[] { "名称", "数量" }, table.Columns.Select(c => c.Name));
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(new[] { "B", "C" }, table.Rows.Select(r => Convert.ToString(r[0])));
    }

    [Fact]
    public void Custom_sql_script_supports_alter_update_and_insert()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_stage",
            Name = "加工脚本",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            CustomSql = """
                CREATE TEMP TABLE stage AS SELECT "名称", "数量" FROM __raw WHERE "数量" >= 2;
                ALTER TABLE stage ADD COLUMN "标记" VARCHAR;
                UPDATE stage SET "标记" = '大额';
                INSERT INTO stage VALUES ('合计', 99, '汇总');
                SELECT "名称", "数量", "标记" FROM stage ORDER BY "名称"
                """
        };

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(new[] { "名称", "数量", "标记" }, table.Columns.Select(c => c.Name));
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(new[] { "B", "C", "合计" }, table.Rows.Select(r => Convert.ToString(r[0])));
        Assert.Equal("大额", Convert.ToString(table.Rows[0][2]));
        Assert.Equal("汇总", Convert.ToString(table.Rows[2][2]));
    }

    // ------------------------------------------------------------ hand-written tables

    [Fact]
    public void Inline_table_reads_typed_cells_and_warns_on_bad_values()
    {
        var source = new DataSourceDefinition
        {
            Id = "ds_inline",
            Name = "手填",
            Type = "inline",
            InlineColumns =
            {
                new InlineColumn { Name = "月份", Type = "Text" },
                new InlineColumn { Name = "数量", Type = "Number" },
                new InlineColumn { Name = "日期", Type = "Date" },
                new InlineColumn { Name = "合格", Type = "Bool" }
            },
            InlineRows =
            {
                new List<string?> { "2026-01", "120", "2026-01-05", "是" },
                new List<string?> { "2026-02", "abc", "", "否" }
            }
        };

        using var env = new TestEnv();
        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(new[] { "月份", "数量", "日期", "合格" }, table.Columns.Select(c => c.Name));
        Assert.Equal(new[] { "Text", "Number", "Date", "Bool" }, table.Columns.Select(c => c.Type));
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(120d, Convert.ToDouble(table.Rows[0][1]));
        Assert.Equal(new DateTime(2026, 1, 5), table.Rows[0][2]);
        Assert.Equal(true, table.Rows[0][3]);
        Assert.Null(table.Rows[1][1]);                       // bad number -> null
        Assert.Contains(table.Warnings, w => w.Contains("不是有效数字"));
    }

    [Fact]
    public void Inline_table_can_be_generated_by_sql()
    {
        var source = new DataSourceDefinition
        {
            Id = "ds_inline_sql",
            Name = "SQL 手填",
            Type = "inline",
            CustomSql = "SELECT '2026-01' AS \"月份\", 120 AS \"数量\" UNION ALL SELECT '2026-02', 135"
        };

        using var env = new TestEnv();
        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(new[] { "月份", "数量" }, table.Columns.Select(c => c.Name));
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(135d, Convert.ToDouble(table.Rows[1][1]));
    }

    [Fact]
    public void Inline_table_supports_computed_columns()
    {
        var source = new DataSourceDefinition
        {
            Id = "ds_inline_cc",
            Name = "手填+计算列",
            Type = "inline",
            InlineColumns = { new InlineColumn { Name = "数量", Type = "Number" } },
            InlineRows = { new List<string?> { "5" } },
            ComputedColumns = { new ComputedColumn { Name = "翻倍", Expression = "\"数量\" * 2" } }
        };

        using var env = new TestEnv();
        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(new[] { "数量", "翻倍" }, table.Columns.Select(c => c.Name));
        Assert.Equal(10d, Convert.ToDouble(table.Rows[0][1]));
    }

    // ------------------------------------------------------------ computed columns

    [Fact]
    public void Computed_columns_are_added_with_their_format()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_cc",
            Name = "计算列",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            ComputedColumns =
            {
                new ComputedColumn { Name = "登记日期", Expression = "CAST(\"日期\" AS DATE)", Format = "yyyy-MM-dd" },
                new ComputedColumn { Name = "数量翻倍", Expression = "\"数量\" * 2", Format = "#,##0" }
            }
        };

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(new[] { "名称", "类别", "数量", "日期", "登记日期", "数量翻倍" },
            table.Columns.Select(c => c.Name));
        Assert.Equal("Date", table.Columns[4].Type);
        Assert.Equal("yyyy-MM-dd", table.Columns[4].Format);
        Assert.Equal("#,##0", table.Columns[5].Format);
        Assert.Equal(2d, Convert.ToDouble(table.Rows[0][5]));   // 1 * 2
        Assert.Equal(6d, Convert.ToDouble(table.Rows[2][5]));   // 3 * 2
    }

    [Fact]
    public void Computed_columns_can_be_filtered_on()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_cc_filter",
            Name = "计算列过滤",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            ComputedColumns =
            {
                new ComputedColumn { Name = "档位", Expression = "CASE WHEN \"数量\" >= 2 THEN '大' ELSE '小' END" }
            },
            Filters = { new FilterDefinition { Field = "档位", Operator = "=", Value = "大" } }
        };

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(2, table.Rows.Count);          // B (2) and C (3)
        Assert.All(table.Rows, row => Assert.Equal("大", Convert.ToString(row[4])));
    }

    [Fact]
    public void Computed_columns_reject_duplicates_bad_names_and_statements()
    {
        using var env = new TestEnv();
        DataSourceDefinition Source(params ComputedColumn[] columns) => new()
        {
            Id = "ds_cc_bad",
            Name = "计算列非法",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            ComputedColumns = columns.ToList()
        };

        var duplicateOfSource = Assert.Throws<InvalidOperationException>(() =>
            new XlsxService(env.Files).Read(Source(new ComputedColumn { Name = "名称", Expression = "1" })));
        Assert.Contains("重名", duplicateOfSource.Message);

        var duplicateNames = Assert.Throws<InvalidOperationException>(() =>
            new XlsxService(env.Files).Read(Source(
                new ComputedColumn { Name = "A", Expression = "1" },
                new ComputedColumn { Name = "a", Expression = "2" })));
        Assert.Contains("重复", duplicateNames.Message);

        var statement = Assert.Throws<InvalidOperationException>(() =>
            new XlsxService(env.Files).Read(Source(new ComputedColumn { Name = "X", Expression = "1; DROP TABLE t" })));
        Assert.Contains("分号", statement.Message);
    }

    [Fact]
    public void Computed_columns_can_be_used_by_custom_sql()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_cc_sql",
            Name = "计算列+SQL",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            ComputedColumns =
            {
                new ComputedColumn { Name = "年月", Expression = "strftime(CAST(\"日期\" AS TIMESTAMP), '%Y-%m')" },
                new ComputedColumn { Name = "登记日期", Expression = "CAST(\"日期\" AS DATE)" }
            },
            CustomSql = "SELECT \"名称\", \"年月\", \"登记日期\" FROM __raw WHERE \"年月\" = '2026-01'"
        };

        var table = new XlsxService(env.Files).Read(source);

        var row = Assert.Single(table.Rows);
        Assert.Equal("A", Convert.ToString(row[0]));
        Assert.Equal("2026-01", Convert.ToString(row[1]));
        Assert.NotNull(row[2]);
    }

    [Fact]
    public void Custom_sql_script_can_use_and_alter_a_view()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_view",
            Name = "视图脚本",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            CustomSql = """
                CREATE OR REPLACE VIEW big AS SELECT "名称", "数量" FROM __raw WHERE "数量" >= 2;
                ALTER VIEW big RENAME TO bigger;
                SELECT "名称", "数量" FROM bigger ORDER BY "名称"
                """
        };

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(new[] { "名称", "数量" }, table.Columns.Select(c => c.Name));
        Assert.Equal(new[] { "B", "C" }, table.Rows.Select(r => Convert.ToString(r[0])));
    }

    [Fact]
    public void Custom_sql_script_must_end_with_a_query()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_script2",
            Name = "脚本数据源2",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            CustomSql = "CREATE TEMP TABLE keep AS SELECT 1 AS a"
        };

        var error = Assert.Throws<InvalidOperationException>(() => new XlsxService(env.Files).Read(source));
        Assert.Contains("最后一条语句", error.Message);
    }

    private static void SetCell(IXLCell cell, object? value)
    {
        switch (value)
        {
            case null: break;
            case string text: cell.Value = text; break;
            case double number: cell.Value = number; break;
            case int integer: cell.Value = integer; break;
            case DateTime date: cell.Value = date; break;
            default: cell.Value = value.ToString(); break;
        }
    }

    [Fact]
    public void Date_filters_match_by_day_with_slash_or_iso_input()
    {
        using var env = new TestEnv();
        DataSourceDefinition Source(Func<DataSourceDefinition, DataSourceDefinition> configure)
        {
            var source = new DataSourceDefinition
            {
                Id = "ds_date_filter",
                Name = "日期筛选",
                Type = "inline",
                InlineColumns = { new InlineColumn { Name = "登记日期", Type = "timestamp" } },
                InlineRows =
                {
                    new List<string?> { "2025-11-18 10:30:00" },
                    new List<string?> { "2025-11-19 09:00:00" }
                }
            };
            return configure(source);
        }

        var xlsx = new XlsxService(env.Files);

        // 2025/11/18 -> 按天比较，能命中 10:30:00 那行
        var slash = Source(s => { s.Filters.Add(new FilterDefinition { Field = "登记日期", Operator = "=", Value = "2025/11/18" }); return s; });
        Assert.Single(xlsx.Read(slash).Rows);

        // 完整时间戳精确匹配
        var exact = Source(s => { s.Filters.Add(new FilterDefinition { Field = "登记日期", Operator = "=", Value = "2025-11-18 10:30:00" }); return s; });
        Assert.Single(xlsx.Read(exact).Rows);

        // 区间 / IN
        var range = Source(s => { s.Filters.Add(new FilterDefinition { Field = "登记日期", Operator = ">=", Value = "2025-11-18" }); return s; });
        Assert.Equal(2, xlsx.Read(range).Rows.Count);

        var inList = Source(s => { s.Filters.Add(new FilterDefinition { Field = "登记日期", Operator = "in", Value = "2025/11/19" }); return s; });
        Assert.Single(xlsx.Read(inList).Rows);
    }

    [Fact]
    public void Text_date_filters_compare_parsed_dates()
    {
        using var env = new TestEnv();
        var source = new DataSourceDefinition
        {
            Id = "ds_text_date_filter",
            Name = "文本日期",
            Type = "inline",
            InlineColumns = { new InlineColumn { Name = "登记日期", Type = "text" } },
            InlineRows =
            {
                new List<string?> { "2025/11/18" },
                new List<string?> { "2025/11/19" }
            },
            Filters = { new FilterDefinition { Field = "登记日期", Operator = "=", Value = "2025-11-18" } }
        };

        Assert.Single(new XlsxService(env.Files).Read(source).Rows);
    }

    [Fact]
    public void Empty_multi_select_means_all_for_in_filters()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_multi_filter", Name = "cat", Project = "默认项目", Type = "enum",
            Multiple = true, Optional = true, Options = { "甲", "乙" }
        });
        var source = new DataSourceDefinition
        {
            Id = "ds_multi_filter",
            Name = "多选筛选",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            Filters = { new FilterDefinition { Field = "类别", Operator = "in", Value = "{{p:cat}}" } }
        };
        var xlsx = new XlsxService(env.Files, env.Store);

        // 全部：空数组不参与过滤
        Assert.Equal(3, xlsx.Read(source, new Dictionary<string, string> { ["cat"] = "[]" }).Rows.Count);
        Assert.Equal(2, xlsx.Read(source, new Dictionary<string, string> { ["cat"] = "[\"甲\"]" }).Rows.Count);
        Assert.Equal(3, xlsx.Read(source, new Dictionary<string, string> { ["cat"] = "[\"甲\",\"乙\"]" }).Rows.Count);
    }

    [Fact]
    public void Custom_total_row_keywords_replace_the_defaults()
    {
        using var env = new TestEnv();
        var path = env.PathOf("custom-total.xlsx");
        WriteBook(path, new[] { "名称", "数量" },
            new object?[] { "全公司合计", 9 },
            new object?[] { "A", 1 },
            new object?[] { "B", 2 });

        var custom = Source("明细", path);
        custom.TotalRowKeywords = new List<string> { "全公司合计" };

        var table = new XlsxService(env.Files).Read(custom);

        Assert.Equal(2, table.Rows.Count);
        Assert.Contains(table.Warnings, warning => warning.Contains("合计行"));

        // 自定义词表替换默认值：只写「公司合计」时，行首的「合计」不再被判为合计行。
        var replaced = Source("明细", path);
        replaced.TotalRowKeywords = new List<string> { "公司合计" };

        var kept = new XlsxService(env.Files).Read(replaced);
        Assert.Equal(3, kept.Rows.Count);
    }

    [Fact]
    public void Default_total_row_keywords_apply_when_the_list_is_empty()
    {
        using var env = new TestEnv();
        var path = env.PathOf("default-total.xlsx");
        WriteBook(path, new[] { "名称", "数量" },
            new object?[] { "合　计", 9 },
            new object?[] { "A", 1 });

        var source = Source("明细", path);

        var table = new XlsxService(env.Files).Read(source);

        // 全角空格的「合　计」也会被识别，行首合计被跳过。
        Assert.Single(table.Rows);
        Assert.Contains(table.Warnings, warning => warning.Contains("合计行"));
    }

    [Fact]
    public void Mid_data_totals_row_can_be_skipped_instead_of_stopping()
    {
        using var env = new TestEnv();
        var path = env.PathOf("mid-total.xlsx");
        WriteBook(path, new[] { "名称", "数量" },
            new object?[] { "A", 1 },
            new object?[] { "合计", 9 },
            new object?[] { "B", 2 });

        var stop = Source("明细", path);
        var stopped = new XlsxService(env.Files).Read(stop);
        Assert.Single(stopped.Rows);
        Assert.Contains(stopped.Warnings, warning => warning.Contains("停止读取"));

        var skip = Source("明细", path);
        skip.TotalRowAction = "skip";
        var skipped = new XlsxService(env.Files).Read(skip);
        Assert.Equal(2, skipped.Rows.Count);
        Assert.Contains(skipped.Warnings, warning => warning.Contains("已跳过并继续读取"));
    }

    [Fact]
    public void Leading_totals_row_is_still_skipped_in_skip_mode()
    {
        using var env = new TestEnv();
        var path = env.PathOf("leading-total-skip.xlsx");
        WriteBook(path, new[] { "名称", "数量" },
            new object?[] { "合计", 9 },
            new object?[] { "A", 1 },
            new object?[] { "B", 2 });

        var source = Source("明细", path);
        source.TotalRowAction = "skip";

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(2, table.Rows.Count);
    }
}
