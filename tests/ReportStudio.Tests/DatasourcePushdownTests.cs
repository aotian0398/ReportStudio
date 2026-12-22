using Microsoft.Data.Sqlite;
using ReportStudio.Data;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Filter / pre-aggregation pushdown: the database must do the filtering and grouping instead of
/// the app pulling every row into memory.
/// </summary>
public class DatasourcePushdownTests
{
    private static string CreateSqlite(TestEnv env)
    {
        var path = env.PathOf("samples/下推测试.db");
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE sales (
                id INTEGER PRIMARY KEY,
                company TEXT NOT NULL,
                category TEXT,
                qty REAL,
                note TEXT
            );
            """;
        command.ExecuteNonQuery();

        using var insert = connection.CreateCommand();
        insert.CommandText = "INSERT INTO sales (id, company, category, qty, note) VALUES ($id, $c, $g, $q, $n)";
        var id = insert.CreateParameter(); id.ParameterName = "$id"; insert.Parameters.Add(id);
        var company = insert.CreateParameter(); company.ParameterName = "$c"; insert.Parameters.Add(company);
        var category = insert.CreateParameter(); category.ParameterName = "$g"; insert.Parameters.Add(category);
        var qty = insert.CreateParameter(); qty.ParameterName = "$q"; insert.Parameters.Add(qty);
        var note = insert.CreateParameter(); note.ParameterName = "$n"; insert.Parameters.Add(note);

        var rows = new (int Id, string Company, string Category, double Qty, string Note)[]
        {
            (1, "浦东", "抢修", 10, "网格热线"),
            (2, "浦东", "抢修", 20, "电话"),
            (3, "浦东", "计划", 5, "网格热线"),
            (4, "闵行", "抢修", 7, "网格热线"),
            (5, "闵行", "计划", 3, "电话")
        };
        foreach (var row in rows)
        {
            id.Value = row.Id;
            company.Value = row.Company;
            category.Value = row.Category;
            qty.Value = row.Qty;
            note.Value = row.Note;
            insert.ExecuteNonQuery();
        }

        return path;
    }

    private static DataSourceDefinition Source() => new()
    {
        Id = "ds_pushdown",
        Name = "下推测试",
        Type = "sqlite",
        FilePath = "samples/下推测试.db",
        Table = "sales",
        Columns =
        {
            new DataSourceColumn { Name = "id", Type = "Number" },
            new DataSourceColumn { Name = "company", Type = "Text" },
            new DataSourceColumn { Name = "category", Type = "Text" },
            new DataSourceColumn { Name = "qty", Type = "Number" },
            new DataSourceColumn { Name = "note", Type = "Text" }
        }
    };

    // ---------------------------------------------------------------- generated SQL

    [Fact]
    public void Equality_filters_become_a_where_clause()
    {
        var source = Source();
        source.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "浦东" });

        var sql = DatabaseSourceReader.DescribePushDown(source);

        Assert.Contains("WHERE", sql);
        Assert.Contains("\"company\" = '浦东'", sql);
        Assert.Contains("FROM (SELECT * FROM \"sales\") AS __rs_src", sql);
    }

    [Fact]
    public void Parameter_filters_are_rendered_as_typed_literals()
    {
        var source = Source();
        source.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "{{p:公司}}" });

        var sql = DatabaseSourceReader.DescribePushDown(source,
            new Dictionary<string, string> { ["公司"] = "闵行" },
            new Dictionary<string, string> { ["公司"] = "text" });

        Assert.Contains("\"company\" = '闵行'", sql);
    }

    [Fact]
    public void An_optional_parameter_left_empty_drops_the_condition()
    {
        var source = Source();
        source.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "{{p:公司}}" });

        var sql = DatabaseSourceReader.DescribePushDown(source,
            new Dictionary<string, string> { ["公司"] = "" },
            new Dictionary<string, string> { ["公司"] = "text" },
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "公司" });

        Assert.DoesNotContain("WHERE", sql);
    }

    [Fact]
    public void Multi_select_parameters_become_an_in_list()
    {
        var source = Source();
        source.Filters.Add(new FilterDefinition { Field = "company", Operator = "in", Value = "{{p:公司}}" });

        var sql = DatabaseSourceReader.DescribePushDown(source,
            new Dictionary<string, string> { ["公司"] = "[\"浦东\",\"闵行\"]" },
            new Dictionary<string, string> { ["公司"] = "enum" });

        Assert.Contains("\"company\" IN ('浦东', '闵行')", sql);
    }

    [Fact]
    public void Literal_in_lists_and_null_checks_are_translated()
    {
        var source = Source();
        source.Filters.Add(new FilterDefinition { Field = "category", Operator = "in", Value = "抢修，计划" });
        source.Filters.Add(new FilterDefinition { Field = "note", Operator = "isnull" });

        var sql = DatabaseSourceReader.DescribePushDown(source);

        Assert.Contains("\"category\" IN ('抢修', '计划')", sql);
        Assert.Contains("\"note\" IS NULL", sql);
    }

    [Fact]
    public void Text_contains_becomes_a_case_insensitive_like()
    {
        var source = Source();
        source.Filters.Add(new FilterDefinition { Field = "note", Operator = "contains", Value = "网格" });

        var sql = DatabaseSourceReader.DescribePushDown(source);

        Assert.Contains("LOWER(\"note\") LIKE LOWER('%网格%')", sql);
    }

    [Fact]
    public void Unsupported_or_unknown_filters_are_left_to_the_in_memory_pass()
    {
        var source = Source();
        // Number column + contains → not pushed down.
        source.Filters.Add(new FilterDefinition { Field = "qty", Operator = "contains", Value = "1" });
        // Unknown column → not pushed down.
        source.Filters.Add(new FilterDefinition { Field = "不存在", Operator = "=", Value = "x" });

        var sql = DatabaseSourceReader.DescribePushDown(source);

        Assert.DoesNotContain("WHERE", sql);
    }

    [Fact]
    public void Parameterized_contains_filter_is_pushed_with_typed_value()
    {
        var source = Source();
        source.Filters.Add(new FilterDefinition { Field = "note", Operator = "contains", Value = "{{p:关键词}}" });

        var sql = DatabaseSourceReader.DescribePushDown(source,
            new Dictionary<string, string> { ["关键词"] = "网格" },
            new Dictionary<string, string> { ["关键词"] = "text" });

        Assert.Contains("LOWER(\"note\") LIKE LOWER('%网格%')", sql);
        Assert.DoesNotContain("{{", sql);
    }

    [Fact]
    public void Quoted_parameter_like_filter_and_startswith_are_pushed()
    {
        var source = Source();
        source.Filters.Add(new FilterDefinition { Field = "note", Operator = "startswith", Value = "'{{p:前缀}}'" });

        var sql = DatabaseSourceReader.DescribePushDown(source,
            new Dictionary<string, string> { ["前缀"] = "网格" },
            new Dictionary<string, string> { ["前缀"] = "text" });

        Assert.Contains("LOWER(\"note\") LIKE LOWER('网格%')", sql);
        Assert.DoesNotContain("{{", sql);
    }

    [Fact]
    public void Datasource_query_sql_parameters_are_substituted_before_pushdown()
    {
        var source = Source();
        source.DbSql = "SELECT company, qty FROM sales WHERE qty >= {{p:min}} AND company = '{{p:company}}'";
        source.Filters.Add(new FilterDefinition { Field = "category", Operator = "=", Value = "{{p:category}}" });

        var sql = DatabaseSourceReader.DescribePushDown(source,
            new Dictionary<string, string> { ["min"] = "10", ["company"] = "浦东", ["category"] = "抢修" },
            new Dictionary<string, string> { ["min"] = "number", ["company"] = "text", ["category"] = "text" });

        Assert.Contains("FROM (SELECT company, qty FROM sales WHERE qty >= 10 AND company = '浦东') AS __rs_src", sql);
        Assert.Contains("\"category\" = '抢修'", sql);
        Assert.DoesNotContain("{{", sql);
    }

    [Fact]
    public void Datasource_query_sql_uses_parameter_types_for_typed_literals()
    {
        var source = Source();
        source.DbSql = "SELECT * FROM sales WHERE qty >= {{p:min}} AND company = {{p:company}}";

        var sql = DatabaseSourceReader.DescribePushDown(source,
            new Dictionary<string, string> { ["min"] = "10", ["company"] = "浦'东" },
            new Dictionary<string, string> { ["min"] = "number", ["company"] = "text" });

        Assert.Contains("qty >= 10", sql);
        Assert.Contains("company = '浦''东'", sql);
    }

    [Fact]
    public void Row_security_parameters_are_substituted_in_pushdown()
    {
        var source = Source();
        source.Filters.Add(new FilterDefinition { Field = "category", Operator = "=", Value = "抢修" });

        var sql = DatabaseSourceReader.DescribePushDown(source,
            new Dictionary<string, string> { ["公司"] = "浦东" },
            new Dictionary<string, string> { ["公司"] = "text" },
            rowSecurity: new List<string> { "\"company\" = {{p:公司}}" });

        Assert.Contains("\"company\" = '浦东'", sql);
        Assert.DoesNotContain("{{", sql);
    }

    [Fact]
    public void No_column_snapshot_means_no_pushdown()
    {
        var source = Source();
        source.Columns.Clear();
        source.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "浦东" });

        var sql = DatabaseSourceReader.DescribePushDown(source);

        Assert.DoesNotContain("WHERE", sql);
    }

    [Fact]
    public void Pre_aggregation_generates_group_by()
    {
        var source = Source();
        source.GroupBy.Add("company");
        source.Aggregates.Add(new PreAggregateColumn { Function = "sum", Field = "qty", Alias = "数量合计" });
        source.Aggregates.Add(new PreAggregateColumn { Function = "count" });
        source.Filters.Add(new FilterDefinition { Field = "category", Operator = "=", Value = "抢修" });

        var sql = DatabaseSourceReader.DescribePushDown(source);

        Assert.Contains("SELECT \"company\", SUM(\"qty\") AS \"数量合计\", COUNT(*) AS \"count\"", sql);
        Assert.Contains("WHERE \"category\" = '抢修'", sql);
        Assert.Contains("GROUP BY \"company\"", sql);
    }

    [Fact]
    public void Mysql_uses_backtick_quoting()
    {
        var source = Source();
        source.Type = "mysql";
        source.Table = "sales";
        source.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "浦东" });

        var sql = DatabaseSourceReader.DescribePushDown(source);

        Assert.Contains("`company` = '浦东'", sql);
        Assert.Contains("FROM (`sales`)".Replace("`sales`", "SELECT * FROM `sales`"), sql);
    }

    [Fact]
    public void User_sql_is_wrapped_before_filtering()
    {
        var source = Source();
        source.DbSql = "SELECT company, SUM(qty) AS qty FROM sales GROUP BY company;";
        source.Filters.Add(new FilterDefinition { Field = "qty", Operator = ">=", Value = "20" });

        var sql = DatabaseSourceReader.DescribePushDown(source);

        Assert.Contains("FROM (SELECT company, SUM(qty) AS qty FROM sales GROUP BY company) AS __rs_src", sql);
        Assert.Contains("WHERE \"qty\" >= '20'", sql);
    }

    // ---------------------------------------------------------------- real reads

    [Fact]
    public void Pushed_down_filters_return_the_same_rows_as_in_memory_filtering()
    {
        using var env = new TestEnv();
        CreateSqlite(env);

        var source = Source();
        source.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "浦东" });
        source.Filters.Add(new FilterDefinition { Field = "qty", Operator = ">=", Value = "10" });

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(2, table.Rows.Count);
        Assert.All(table.Rows, row => Assert.Equal("浦东", row[1]));
    }

    [Fact]
    public void Pre_aggregated_source_returns_summary_rows()
    {
        using var env = new TestEnv();
        CreateSqlite(env);

        var source = Source();
        source.GroupBy.Add("company");
        source.Aggregates.Add(new PreAggregateColumn { Function = "sum", Field = "qty", Alias = "数量合计" });

        var table = new XlsxService(env.Files).Read(source);

        Assert.Equal(2, table.Rows.Count);
        var pudong = table.Rows.Single(row => Equals(row[0], "浦东"));
        Assert.Equal(35d, Convert.ToDouble(pudong[1]));
        Assert.Contains(table.Warnings, warning => warning.Contains("预聚合"));
    }

    [Fact]
    public void An_empty_optional_filter_reads_every_row()
    {
        using var env = new TestEnv();
        CreateSqlite(env);

        env.Store.Save(new ParameterDefinition
        {
            Id = "p_company", Name = "公司", Project = "默认项目", Type = "enum", Optional = true, Multiple = true
        });

        var source = Source();
        source.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "{{p:公司}}" });

        var table = new XlsxService(env.Files, env.Store).Read(source,
            new Dictionary<string, string> { ["公司"] = "[]" });

        Assert.Equal(5, table.Rows.Count);
    }
}
