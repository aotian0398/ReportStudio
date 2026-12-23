using Microsoft.Data.Sqlite;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Security;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public class ColumnarExtractTests
{
    private static string CreateSqlite(TestEnv env)
    {
        var path = env.PathOf("samples/columnar.db");
        if (File.Exists(path)) return path;
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE sales (
                id INTEGER PRIMARY KEY,
                company TEXT NOT NULL,
                category TEXT NOT NULL,
                qty REAL NOT NULL
            );
            INSERT INTO sales VALUES
                (1, '浦东', '抢修', 10),
                (2, '浦东', '计划', 20),
                (3, '闵行', '抢修', 30),
                (4, '闵行', '计划', 40),
                (5, '浦东', '抢修', 50);
            CREATE TABLE company_meta (
                company TEXT PRIMARY KEY,
                manager TEXT NOT NULL
            );
            INSERT INTO company_meta VALUES ('浦东', '张经理'), ('闵行', '李经理');
            """;
        command.ExecuteNonQuery();
        return path;
    }

    private static DataSourceDefinition Source(TestEnv env, string id = "ds_columnar")
    {
        CreateSqlite(env);
        return new DataSourceDefinition
        {
            Id = id,
            Name = "列式测试",
            Project = "默认项目",
            Type = "sqlite",
            FilePath = "samples/columnar.db",
            Table = "sales",
            Columns =
            {
                new DataSourceColumn { Name = "id", Type = "Number" },
                new DataSourceColumn { Name = "company", Type = "Text" },
                new DataSourceColumn { Name = "category", Type = "Text" },
                new DataSourceColumn { Name = "qty", Type = "Number" }
            }
        };
    }

    private static DataSourceDefinition SourceMeta(TestEnv env)
    {
        CreateSqlite(env);
        return new DataSourceDefinition
        {
            Id = "ds_meta",
            Name = "公司信息",
            Project = "默认项目",
            Type = "sqlite",
            FilePath = "samples/columnar.db",
            Table = "company_meta",
            Columns =
            {
                new DataSourceColumn { Name = "company", Type = "Text" },
                new DataSourceColumn { Name = "manager", Type = "Text" }
            }
        };
    }

    private static TableDefinition GroupedTable(string id = "tbl_columnar", string sourceId = "ds_columnar") => new()
    {
        Id = id,
        Name = "按公司汇总",
        Project = "默认项目",
        SourceId = sourceId,
        GroupBy = "company",
        OrderBy = "数量合计",
        Descending = true,
        Columns =
        {
            new TableColumn { Name = "数量合计", Kind = "agg", Agg = "sum", Field = "qty" },
            new TableColumn { Name = "笔数", Kind = "agg", Agg = "count" }
        }
    };

    [Fact]
    public void Structured_grouped_table_is_pushed_down_to_the_source_database()
    {
        using var env = new TestEnv();
        env.Store.DataSources.Add(Source(env));
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var table = new TableEngine(env.Store, xlsx).Build(GroupedTable(), new DuckDbSession(), null);

        Assert.Equal(new[] { "company", "数量合计", "笔数" }, table.Columns.Select(column => column.Name));
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal("浦东", Convert.ToString(table.Rows[0][0]));
        Assert.Equal(80d, Convert.ToDouble(table.Rows[0][1]));
        Assert.Equal(3d, Convert.ToDouble(table.Rows[0][2]));
        Assert.Equal("闵行", Convert.ToString(table.Rows[1][0]));
        Assert.Equal(70d, Convert.ToDouble(table.Rows[1][1]));
        Assert.Equal(2d, Convert.ToDouble(table.Rows[1][2]));

        // Direct source pushdown must not create a Parquet extract.
        Assert.False(Directory.Exists(env.Paths.ExtractsDir) &&
                     Directory.GetFiles(env.Paths.ExtractsDir, "*.parquet").Length > 0);
    }

    [Fact]
    public void Extract_backed_table_runs_expression_columns_and_reuses_parquet()
    {
        using var env = new TestEnv();
        var source = Source(env);
        source.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "{{p:company}}" });
        env.Store.DataSources.Add(source);
        var tableDefinition = GroupedTable();
        tableDefinition.Columns.Add(new TableColumn
        {
            Name = "双倍数量", Kind = "expression", Expression = "[数量合计] * 2"
        });
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var engine = new TableEngine(env.Store, xlsx);
        var parameters = new Dictionary<string, string> { ["company"] = "浦东" };

        TableData first;
        using (var db = new DuckDbSession())
            first = engine.Build(tableDefinition, db, parameters);

        Assert.Equal(new[] { "company", "数量合计", "笔数", "双倍数量" },
            first.Columns.Select(column => column.Name));
        var row = Assert.Single(first.Rows);
        Assert.Equal("浦东", row[0]);
        Assert.Equal(80d, Convert.ToDouble(row[1]));
        Assert.Equal(3d, Convert.ToDouble(row[2]));
        Assert.Equal(160d, Convert.ToDouble(row[3]));

        var parquetFiles = Directory.GetFiles(env.Paths.ExtractsDir, "*.parquet");
        var parquet = Assert.Single(parquetFiles);
        Assert.True(new FileInfo(parquet).Length > 0);
        Assert.Single(Directory.GetFiles(env.Paths.ExtractsDir, "*.json"));
        var info = xlsx.EnsureDatabaseExtract(source, parameters);
        Assert.NotNull(info);
        Assert.Equal(3, info!.RowCount);
        var firstWrite = File.GetLastWriteTimeUtc(parquet);

        // The second build reuses the extract rather than querying/writing it again.
        using (var db = new DuckDbSession())
            engine.Build(tableDefinition, db, parameters);
        Assert.Equal(firstWrite, File.GetLastWriteTimeUtc(parquet));
    }

    [Fact]
    public void Direct_grouped_pushdown_applies_parameterized_table_and_column_filters()
    {
        using var env = new TestEnv();
        env.Store.DataSources.Add(Source(env));
        env.Store.Parameters.Add(new ParameterDefinition
        {
            Id = "p_company", Name = "company", Project = "默认项目", Type = "text", Optional = true
        });
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var engine = new TableEngine(env.Store, xlsx);
        var table = GroupedTable();
        table.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "{{p:company}}" });
        table.Columns.Add(new TableColumn
        {
            Name = "抢修数量",
            Kind = "agg",
            Agg = "sum",
            Field = "qty",
            Filters = { new FilterDefinition { Field = "category", Operator = "=", Value = "抢修" } }
        });

        using (var db = new DuckDbSession())
        {
            var all = engine.Build(table, db, null);
            Assert.Equal(2, all.Rows.Count);
            var p = all.Rows.Single(row => Convert.ToString(row[0]) == "浦东");
            Assert.Equal(60d, Convert.ToDouble(p[3]));
        }
        using (var db = new DuckDbSession())
        {
            var minHang = engine.Build(table, db, new Dictionary<string, string> { ["company"] = "闵行" });
            var row = Assert.Single(minHang.Rows);
            Assert.Equal("闵行", Convert.ToString(row[0]));
            Assert.Equal(30d, Convert.ToDouble(row[3]));
        }
        Assert.False(Directory.Exists(env.Paths.ExtractsDir) &&
                     Directory.GetFiles(env.Paths.ExtractsDir, "*.parquet").Length > 0);
    }

    [Fact]
    public void Extract_backed_detail_table_supports_ordering_and_expression()
    {
        using var env = new TestEnv();
        env.Store.DataSources.Add(Source(env));
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var definition = new TableDefinition
        {
            Id = "tbl_extract_detail",
            Name = "明细表达式",
            Project = "默认项目",
            SourceId = "ds_columnar",
            OrderBy = "company",
            Columns =
            {
                new TableColumn { Name = "company", Kind = "field", Field = "company" },
                new TableColumn { Name = "qty", Kind = "field", Field = "qty" },
                new TableColumn { Name = "double_qty", Kind = "expression", Expression = "[qty] * 2" }
            }
        };
        using var db = new DuckDbSession();
        var table = new TableEngine(env.Store, xlsx).Build(definition, db, null);

        Assert.Equal(5, table.Rows.Count);
        Assert.Equal(20d, Convert.ToDouble(table.Rows[0][2]));
        Assert.True(xlsx.EnsureDatabaseExtract(env.Store.DataSources.First(d => d.Id == "ds_columnar"), null) is not null);
        Assert.Single(Directory.GetFiles(env.Paths.ExtractsDir, "*.parquet"));
    }

    [Fact]
    public void Extract_respects_row_security_in_key_and_contents()
    {
        using var env = new TestEnv();
        var source = Source(env);
        source.RowSecurity.Add(new RowSecurityRule
        {
            Roles = new List<string>(),
            Clause = "\"company\" = '浦东'"
        });
        env.Store.DataSources.Add(source);
        var xlsx = new XlsxService(env.Files, env.Store,
            new RowSecurityContext { Role = "Member" }, env.Paths);
        var tableDefinition = GroupedTable();
        tableDefinition.Columns.Add(new TableColumn
        {
            Name = "双倍数量", Kind = "expression", Expression = "[数量合计] * 2"
        });

        using var db = new DuckDbSession();
        var table = new TableEngine(env.Store, xlsx).Build(tableDefinition, db, null);

        var row = Assert.Single(table.Rows);
        Assert.Equal("浦东", row[0]);
        Assert.Equal(80d, Convert.ToDouble(row[1]));
    }

    [Fact]
    public void Source_post_processing_is_materialised_and_applied_over_parquet()
    {
        using var env = new TestEnv();
        var source = Source(env);
        source.ComputedColumns.Add(new ComputedColumn { Name = "qty_copy", Expression = "\"qty\" * 2" });
        source.RowFilterSql = "\"company\" = '浦东'";
        source.SelectedColumns = new List<string> { "company", "qty_copy" };
        env.Store.DataSources.Add(source);
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);

        var info = xlsx.EnsureDatabaseExtract(source, null);
        Assert.NotNull(info);
        Assert.Equal(5, info!.RowCount);

        var table = new TableDefinition
        {
            Id = "tbl_post_processed",
            Name = "后处理抽取",
            Project = "默认项目",
            SourceId = "ds_columnar",
            GroupBy = "company",
            Columns =
            {
                new TableColumn { Name = "数量合计", Kind = "agg", Agg = "sum", Field = "qty_copy" }
            }
        };
        using var db = new DuckDbSession();
        var result = new TableEngine(env.Store, xlsx).Build(table, db, null);
        var row = Assert.Single(result.Rows);
        Assert.Equal("浦东", row[0]);
        Assert.Equal(160d, Convert.ToDouble(row[1]));
    }

    [Fact]
    public void Table_join_over_database_sources_uses_parquet_extracts()
    {
        using var env = new TestEnv();
        env.Store.DataSources.Add(Source(env));
        env.Store.DataSources.Add(SourceMeta(env));
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var table = new TableDefinition
        {
            Id = "tbl_join_extract",
            Name = "公司汇总带负责人",
            Project = "默认项目",
            SourceId = "ds_columnar",
            GroupBy = "ds_columnar.company",
            Columns =
            {
                new TableColumn { Name = "负责人", Kind = "agg", Agg = "max", Field = "ds_meta.manager" },
                new TableColumn { Name = "数量合计", Kind = "agg", Agg = "sum", Field = "ds_columnar.qty" }
            },
            Joins =
            {
                new TableJoin
                {
                    Kind = "datasource",
                    SourceId = "ds_meta",
                    Type = "left",
                    Alias = "ds_meta",
                    On = { new JoinField { Left = "ds_columnar.company", Right = "ds_meta.company" } }
                }
            },
            OrderBy = "数量合计",
            Descending = true
        };
        using var db = new DuckDbSession();
        var result = new TableEngine(env.Store, xlsx).Build(table, db, null);

        Assert.Equal(2, result.Rows.Count);
        Assert.Equal("张经理", Convert.ToString(result.Rows[0][1]));
        Assert.Equal(80d, Convert.ToDouble(result.Rows[0][2]));
        Assert.Equal("李经理", Convert.ToString(result.Rows[1][1]));
        Assert.Equal(70d, Convert.ToDouble(result.Rows[1][2]));
        Assert.Equal(2, Directory.GetFiles(env.Paths.ExtractsDir, "*.parquet").Length);
    }

    [Fact]
    public void Empty_source_extracts_to_readable_parquet()
    {
        using var env = new TestEnv();
        var source = Source(env);
        source.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "不存在" });
        env.Store.DataSources.Add(source);
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var info = xlsx.EnsureDatabaseExtract(source, null);
        Assert.NotNull(info);
        Assert.Equal(0, info!.RowCount);

        var definition = GroupedTable();
        definition.Columns.Add(new TableColumn
        {
            Name = "表达式", Kind = "expression", Expression = "[数量合计] * 2"
        });
        using var db = new DuckDbSession();
        var table = new TableEngine(env.Store, xlsx).Build(definition, db, null);
        Assert.Empty(table.Rows);
        Assert.Contains(table.Warnings, warning => warning.Contains("没有匹配的数据行"));
    }

    [Fact]
    public void Refresh_recreates_extract_after_source_changes()
    {
        using var env = new TestEnv();
        var source = Source(env);
        env.Store.DataSources.Add(source);
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);

        var first = xlsx.EnsureDatabaseExtract(source, null);
        Assert.NotNull(first);
        Assert.Equal(5, first!.RowCount);
        Assert.Equal("默认项目", first.Project);

        var dbPath = env.PathOf("samples/columnar.db");
        using (var connection = new SqliteConnection($"Data Source={dbPath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO sales VALUES (6, '浦东', '抢修', 5)";
            command.ExecuteNonQuery();
        }

        // Reading without refresh still reuses the old Parquet extract.
        var cached = xlsx.EnsureDatabaseExtract(source, null);
        Assert.Equal(5, cached!.RowCount);

        var refreshed = xlsx.RefreshDatabaseExtract(source, null);
        Assert.NotNull(refreshed);
        Assert.Equal(6, refreshed!.RowCount);
        Assert.Equal(first.Key, refreshed.Key);
        Assert.Equal(6, xlsx.EnsureDatabaseExtract(source, null)!.RowCount);
    }

    [Fact]
    public void Extract_store_enforces_tenant_disk_quota()
    {
        using var env = new TestEnv();
        var directory = Path.Combine(env.Root, "quota-extracts");
        Directory.CreateDirectory(directory);
        var store = new ColumnarExtractStore(directory, maxBytes: 50);
        var key = "ext_" + new string('a', 40);

        var error = Assert.Throws<InvalidOperationException>(() => store.GetOrCreate(key, tempPath =>
        {
            File.WriteAllBytes(tempPath, new byte[100]);
            return (new List<ColumnInfo> { new() { Name = "id", Type = "Number" } }, 1);
        }, "ds_x", "来源", "默认项目"));

        Assert.Contains("配额", error.Message);
        Assert.Empty(Directory.GetFiles(directory, "*.parquet"));
        Assert.Empty(Directory.GetFiles(directory, "*.json"));
        Assert.Equal(0, store.TotalBytes());

        var info = store.GetOrCreate(key, tempPath =>
        {
            File.WriteAllBytes(tempPath, new byte[20]);
            return (new List<ColumnInfo> { new() { Name = "id", Type = "Number" } }, 1);
        }, "ds_x", "来源", "默认项目");
        Assert.Equal(20, info.Bytes);
        Assert.Equal(20, store.TotalBytes());
        Assert.True(store.Remove(key));
        Assert.Equal(0, store.TotalBytes());
    }

    [Fact]
    public void Custom_sql_source_is_applied_over_extract_in_sandboxed_session()
    {
        using var env = new TestEnv();
        var source = Source(env);
        source.CustomSql = "SELECT company, SUM(qty) AS total FROM __raw GROUP BY company ORDER BY company";
        env.Store.DataSources.Add(source);
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var info = xlsx.EnsureDatabaseExtract(source, null);
        Assert.NotNull(info);
        Assert.Equal(5, info!.RowCount);
        var table = new TableDefinition
        {
            Id = "tbl_custom_sql",
            Name = "自定义SQL抽取",
            Project = "默认项目",
            SourceId = "ds_columnar",
            OrderBy = "company",
            Columns =
            {
                new TableColumn { Name = "company", Kind = "field", Field = "company" },
                new TableColumn { Name = "total", Kind = "field", Field = "total" }
            }
        };
        using var db = new DuckDbSession();
        var result = new TableEngine(env.Store, xlsx).Build(table, db, null);
        Assert.Equal(2, result.Rows.Count);
        var map = result.Rows.ToDictionary(row => Convert.ToString(row[0])!, row => Convert.ToDouble(row[1]));
        Assert.Equal(80d, map["浦东"]);
        Assert.Equal(70d, map["闵行"]);
    }

    [Fact]
    public void Custom_sql_file_functions_are_blocked_in_the_extract_session()
    {
        using var env = new TestEnv();
        var source = Source(env);
        source.CustomSql = "SELECT * FROM read_csv_auto('secret.csv')";
        env.Store.DataSources.Add(source);
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var table = new TableDefinition
        {
            Id = "tbl_custom_sql_unsafe",
            Name = "自定义SQL越权",
            Project = "默认项目",
            SourceId = "ds_columnar",
            OrderBy = "company",
            Columns =
            {
                new TableColumn { Name = "company", Kind = "field", Field = "company" }
            }
        };
        using var db = new DuckDbSession();
        Assert.ThrowsAny<Exception>(() => new TableEngine(env.Store, xlsx).Build(table, db, null));
    }

    [Fact]
    public void Table_plan_describes_source_sql_extract_and_legacy_paths()
    {
        using var env = new TestEnv();
        var source = Source(env);
        env.Store.DataSources.Add(source);
        env.Store.DataSources.Add(SourceMeta(env));
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var engine = new TableEngine(env.Store, xlsx);

        var direct = engine.DescribePlan(GroupedTable());
        Assert.Equal("source-sql", direct.Mode);
        Assert.Contains("GROUP BY", direct.Sql);
        Assert.Contains("ds_columnar", direct.Sources);

        var withExpression = GroupedTable();
        withExpression.Columns.Add(new TableColumn
        {
            Name = "双倍数量", Kind = "expression", Expression = "[数量合计] * 2"
        });
        var extract = engine.DescribePlan(withExpression);
        Assert.Equal("parquet-extract", extract.Mode);
        Assert.Contains("ds_columnar", extract.Sources);

        var joinTable = new TableDefinition
        {
            Id = "tbl_plan_join",
            Name = "JOIN计划",
            Project = "默认项目",
            SourceId = "ds_columnar",
            GroupBy = "ds_columnar.company",
            Columns = { new TableColumn { Name = "数量合计", Kind = "agg", Agg = "sum", Field = "ds_columnar.qty" } },
            Joins =
            {
                new TableJoin
                {
                    Kind = "datasource", SourceId = "ds_meta", Type = "left", Alias = "ds_meta",
                    On = { new JoinField { Left = "ds_columnar.company", Right = "ds_meta.company" } }
                }
            }
        };
        var joinPlan = engine.DescribePlan(joinTable);
        Assert.Equal("parquet-extract", joinPlan.Mode);
        Assert.Equal(new[] { "ds_columnar", "ds_meta" }, joinPlan.Sources);

        var sqlTable = new TableDefinition { Id = "tbl_plan_sql", Name = "SQL", Sql = "SELECT 1 AS x" };
        Assert.Equal("legacy-memory", engine.DescribePlan(sqlTable).Mode);
    }

    [Fact]
    public void Incremental_extract_appends_only_new_rows_and_builds_table()
    {
        using var env = new TestEnv();
        var source = Source(env);
        source.IncrementalColumn = "id";
        env.Store.DataSources.Add(source);
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);

        var first = xlsx.EnsureDatabaseExtract(source, null);
        Assert.NotNull(first);
        Assert.Equal(5, first!.RowCount);
        Assert.Equal("5", first.Watermark);
        Assert.Single(first.Parts!);
        Assert.Contains("part-*.parquet", first.FilePath);
        var partDir = Path.Combine(env.Paths.ExtractsDir, first.Key + "-parts");
        Assert.Single(Directory.GetFiles(partDir, "*.parquet"));
        Assert.Empty(Directory.GetFiles(env.Paths.ExtractsDir, "*.parquet"));

        using (var connection = new SqliteConnection($"Data Source={env.PathOf("samples/columnar.db")}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO sales VALUES (6, '浦东', '抢修', 5)";
            command.ExecuteNonQuery();
        }
        var second = xlsx.EnsureDatabaseExtract(source, null);
        Assert.Equal(6, second!.RowCount);
        Assert.Equal("6", second.Watermark);
        Assert.Equal(2, second.Parts!.Count);
        Assert.Equal(2, Directory.GetFiles(partDir, "*.parquet").Length);

        // No new rows: the watermark stays and no extra part is appended.
        var third = xlsx.EnsureDatabaseExtract(source, null);
        Assert.Equal(6, third!.RowCount);
        Assert.Equal("6", third.Watermark);
        Assert.Equal(2, third.Parts!.Count);

        var table = new TableDefinition
        {
            Id = "tbl_incremental",
            Name = "增量查询",
            Project = "默认项目",
            SourceId = "ds_columnar",
            OrderBy = "id",
            Columns =
            {
                new TableColumn { Name = "id", Kind = "field", Field = "id" },
                new TableColumn { Name = "company", Kind = "field", Field = "company" },
                new TableColumn { Name = "qty", Kind = "field", Field = "qty" },
                new TableColumn { Name = "double_qty", Kind = "expression", Expression = "[qty] * 2" }
            }
        };
        using var db = new DuckDbSession();
        var result = new TableEngine(env.Store, xlsx).Build(table, db, null);
        Assert.Equal(6, result.Rows.Count);
        Assert.Equal(155d, result.Rows.Sum(row => Convert.ToDouble(row[2])));
        Assert.Equal(310d, result.Rows.Sum(row => Convert.ToDouble(row[3])));
    }

    [Fact]
    public void Incremental_extract_refresh_rebuilds_a_single_part()
    {
        using var env = new TestEnv();
        var source = Source(env);
        source.IncrementalColumn = "id";
        env.Store.DataSources.Add(source);
        var xlsx = new XlsxService(env.Files, env.Store, null, env.Paths);
        var first = xlsx.EnsureDatabaseExtract(source, null)!;
        using (var connection = new SqliteConnection($"Data Source={env.PathOf("samples/columnar.db")}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO sales VALUES (6, '浦东', '抢修', 5), (7, '闵行', '计划', 8)";
            command.ExecuteNonQuery();
        }
        var refreshed = xlsx.RefreshDatabaseExtract(source, null)!;
        Assert.Equal(7, refreshed.RowCount);
        Assert.Equal("7", refreshed.Watermark);
        Assert.Single(refreshed.Parts!);
        Assert.Equal(first.Key, refreshed.Key);
        var partDir = Path.Combine(env.Paths.ExtractsDir, refreshed.Key + "-parts");
        Assert.Single(Directory.GetFiles(partDir, "*.parquet"));
    }

    [Fact]
    public void Extract_to_parquet_streams_source_rows_and_reports_schema()
    {
        using var env = new TestEnv();
        var source = Source(env);
        Directory.CreateDirectory(env.Paths.ExtractsDir);
        var path = Path.Combine(env.Paths.ExtractsDir, "manual.parquet");

        var (columns, rowCount) = new DatabaseSourceReader(env.Files).ExtractToParquet(
            source, path, null, null, null, new List<string> { "\"company\" = '浦东'" });

        Assert.Equal(3, rowCount);
        Assert.Equal(new[] { "id", "company", "category", "qty" }, columns.Select(column => column.Name));
        Assert.Equal(new[] { "Number", "Text", "Text", "Number" }, columns.Select(column => column.Type));
        Assert.True(File.Exists(path));
        Assert.True(new FileInfo(path).Length > 0);
    }
}
