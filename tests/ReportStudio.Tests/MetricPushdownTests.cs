using Microsoft.Data.Sqlite;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Metric aggregation push-down: simple metrics over a database source are aggregated by the
/// database instead of materialising every row. Anything the datasource post-processes keeps the
/// regular in-memory path.
/// </summary>
public class MetricPushdownTests
{
    private static DataSourceDefinition Source(TestEnv env)
    {
        var path = env.PathOf("samples/metric-pushdown.db");
        if (!File.Exists(path))
        {
            using var connection = new SqliteConnection($"Data Source={path}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE sales (id INTEGER PRIMARY KEY, company TEXT, qty REAL);
                INSERT INTO sales VALUES (1,'浦东',10),(2,'浦东',20),(3,'闵行',5),(4,'闵行',7);
                """;
            command.ExecuteNonQuery();
        }

        return new DataSourceDefinition
        {
            Id = "ds_metric_push",
            Name = "指标下推",
            Project = "测试项目",
            Type = "sqlite",
            FilePath = "samples/metric-pushdown.db",
            Table = "sales",
            Columns =
            {
                new DataSourceColumn { Name = "id", Type = "Number" },
                new DataSourceColumn { Name = "company", Type = "Text" },
                new DataSourceColumn { Name = "qty", Type = "Number" }
            }
        };
    }

    private static (MetricEngine Engine, XlsxService Xlsx) Services(TestEnv env)
    {
        var xlsx = new XlsxService(env.Files, env.Store);
        return (new MetricEngine(env.Store, xlsx), xlsx);
    }

    private static MetricResult Evaluate(TestEnv env, MetricDefinition metric,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        env.Store.DataSources.Add(Source(env));
        env.Store.Metrics.Add(metric);
        var (engine, _) = Services(env);
        using var db = new DuckDbSession();
        return engine.Evaluate(metric.Id, db, parameters);
    }

    // ---------------------------------------------------------------- sql build

    [Fact]
    public void A_simple_metric_builds_an_aggregate_query()
    {
        using var env = new TestEnv();
        var source = Source(env);

        var sql = MetricSqlPushdown.TryBuild(source,
            new MetricDefinition { Id = "m", Name = "合计", SourceId = source.Id, Agg = "sum", Field = "qty" },
            null, null, null, null, out _);

        Assert.NotNull(sql);
        Assert.StartsWith("SELECT SUM(CAST", sql);
        Assert.Contains("FROM (SELECT * FROM", sql);
        Assert.Contains("\"sales\"", sql);
    }

    [Fact]
    public void Metric_filters_are_pushed_into_the_query()
    {
        using var env = new TestEnv();
        var source = Source(env);

        var sql = MetricSqlPushdown.TryBuild(source, new MetricDefinition
        {
            Id = "m", Name = "浦东合计", SourceId = source.Id, Agg = "sum", Field = "qty",
            Filters = { new FilterDefinition { Field = "company", Operator = "=", Value = "浦东" } }
        }, null, null, null, null, out _);

        Assert.NotNull(sql);
        Assert.Contains("\"company\" = '浦东'", sql);
    }

    [Fact]
    public void Post_processing_disables_the_pushdown()
    {
        using var env = new TestEnv();
        var source = Source(env);
        source.CustomSql = "SELECT * FROM sales";

        Assert.Null(MetricSqlPushdown.TryBuild(source,
            new MetricDefinition { Id = "m", Name = "合计", SourceId = source.Id, Agg = "sum", Field = "qty" },
            null, null, null, null, out _));

        source.CustomSql = null;
        source.RowFilterSql = "\"qty\" > 0";
        Assert.Null(MetricSqlPushdown.TryBuild(source,
            new MetricDefinition { Id = "m", Name = "合计", SourceId = source.Id, Agg = "sum", Field = "qty" },
            null, null, null, null, out _));
    }

    [Fact]
    public void Row_security_is_part_of_the_pushed_query()
    {
        using var env = new TestEnv();
        var source = Source(env);

        var sql = MetricSqlPushdown.TryBuild(source,
            new MetricDefinition { Id = "m", Name = "合计", SourceId = source.Id, Agg = "sum", Field = "qty" },
            null, null, null, new List<string> { "\"company\" = '浦东'" }, out _);

        Assert.Contains("\"company\" = '浦东'", sql);
    }

    // ---------------------------------------------------------------- execution

    [Fact]
    public void A_scalar_metric_returns_the_database_total()
    {
        var result = Evaluate(new TestEnv(), new MetricDefinition
        {
            Id = "m_total", Name = "数量合计", Project = "测试项目",
            SourceId = "ds_metric_push", Agg = "sum", Field = "qty", Format = "#,##0"
        });

        Assert.Equal(42d, Convert.ToDouble(result.Value));
        Assert.Equal("42", result.Display);
    }

    [Fact]
    public void A_grouped_metric_returns_categories()
    {
        var result = Evaluate(new TestEnv(), new MetricDefinition
        {
            Id = "m_by_company", Name = "按公司", Project = "测试项目",
            SourceId = "ds_metric_push", Agg = "sum", Field = "qty", GroupBy = "company"
        });

        Assert.True(result.IsSeries);
        Assert.Equal(new[] { "浦东", "闵行" }, result.Series!.Categories);
        Assert.Equal(new[] { 30d, 12d }, result.Series.Values);
    }

    [Fact]
    public void Pushed_metric_substitutes_parameters_in_query_sql_and_filters()
    {
        using var env = new TestEnv();
        var source = Source(env);
        source.DbSql = "SELECT * FROM sales WHERE company = '{{p:公司}}'";
        env.Store.DataSources.Add(source);
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_company", Name = "公司", Project = "测试项目", Type = "text", DefaultValue = "浦东"
        });
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_min_qty", Name = "minQty", Project = "测试项目", Type = "number", DefaultValue = "10"
        });
        var metric = new MetricDefinition
        {
            Id = "m_param_push", Name = "参数下推", Project = "测试项目",
            SourceId = "ds_metric_push", Agg = "sum", Field = "qty",
            Filters = { new FilterDefinition { Field = "qty", Operator = ">=", Value = "{{p:minQty}}" } }
        };
        env.Store.Metrics.Add(metric);

        var effective = env.Store.EffectiveParameters("测试项目", null);
        var sql = MetricSqlPushdown.TryBuild(source, metric, effective,
            env.Store.ParameterTypes("测试项目"), env.Store.OptionalParameterNames("测试项目"), null, out _);

        Assert.NotNull(sql);
        Assert.Contains("company = '浦东'", sql);
        Assert.Contains("\"qty\" >= 10", sql);
        Assert.DoesNotContain("{{", sql);

        var (engine, _) = Services(env);
        using (var db = new DuckDbSession())
        {
            var result = engine.Evaluate("m_param_push", db, null);
            Assert.Equal(30d, Convert.ToDouble(result.Value));
        }
        using (var db = new DuckDbSession())
        {
            var result = engine.Evaluate("m_param_push", db,
                new Dictionary<string, string> { ["公司"] = "闵行", ["minQty"] = "0" });
            Assert.Equal(12d, Convert.ToDouble(result.Value));
        }
    }

    [Fact]
    public void The_pushed_result_matches_the_in_memory_path()
    {
        using var env = new TestEnv();
        env.Store.DataSources.Add(Source(env));
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_total", Name = "数量合计", Project = "测试项目",
            SourceId = "ds_metric_push", Agg = "sum", Field = "qty"
        });

        var (engine, xlsx) = Services(env);
        using var db = new DuckDbSession();
        var pushed = Convert.ToDouble(engine.Evaluate("m_total", db, null).Value);

        // Same metric, forced through the in-memory path.
        var source = env.Store.DataSources.Single(item => item.Id == "ds_metric_push");
        source.CustomSql = null;
        source.RowFilterSql = null;
        source.ComputedColumns.Add(new ComputedColumn { Name = "原样", Expression = "\"qty\"" });
        var fallback = Convert.ToDouble(new MetricEngine(env.Store, xlsx).Evaluate("m_total", db, null).Value);

        Assert.Equal(fallback, pushed);
    }
}
