using System.Globalization;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

public class MetricEngineTests
{
    private static double Number(MetricResult result) =>
        Convert.ToDouble(result.Value, CultureInfo.InvariantCulture);

    private static MetricResult Evaluate(TestEnv env, string metricId, IReadOnlyDictionary<string, string>? parameters = null)
    {
        var engine = new MetricEngine(env.Store, new XlsxService(env.Files));
        using var db = new DuckDbSession();
        return engine.Evaluate(metricId, db, parameters);
    }

    private static MetricResult EvaluateDraft(TestEnv env, MetricDefinition metric,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        var engine = new MetricEngine(env.Store, new XlsxService(env.Files));
        using var db = new DuckDbSession();
        return engine.EvaluateDefinition(metric, db, parameters);
    }

    [Fact]
    public void Base_metric_over_custom_sql_source_does_not_collide_with_internal_row()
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

        var result = EvaluateDraft(env, new MetricDefinition
        {
            Id = "m_custom",
            Name = "自定义 SQL 计数",
            SourceId = "ds_custom_sql",
            Agg = "count"
        });

        Assert.Equal(3, Number(result));
    }

    [Fact]
    public void Counts_rows()
    {
        using var env = new TestEnv();
        var result = Evaluate(env, "m_count");
        Assert.Equal(3, Number(result));
        Assert.False(result.IsSeries);
    }

    [Fact]
    public void Sums_a_field()
    {
        using var env = new TestEnv();
        Assert.Equal(6, Number(Evaluate(env, "m_qty")));
    }

    [Fact]
    public void Applies_filters()
    {
        using var env = new TestEnv();
        Assert.Equal(2, Number(Evaluate(env, "m_jia")));
    }

    [Fact]
    public void Evaluates_derived_metrics_and_formats_them()
    {
        using var env = new TestEnv();
        var result = Evaluate(env, "m_rate");
        Assert.Equal(2d / 3d, Number(result), 6);
        Assert.Equal("66.67%", result.Display);
    }

    [Fact]
    public void Returns_series_with_categories()
    {
        using var env = new TestEnv();
        var result = Evaluate(env, "m_by_cat");

        Assert.True(result.IsSeries);
        Assert.NotNull(result.Series);
        var values = result.Series!.Categories
            .Zip(result.Series.Values)
            .ToDictionary(x => x.First, x => x.Second);
        Assert.Equal(2, values["甲"]);
        Assert.Equal(1, values["乙"]);
    }

    [Fact]
    public void First_aggregation_follows_source_order()
    {
        using var env = new TestEnv();
        Assert.Equal("A", Evaluate(env, "m_first").Value);
    }

    [Fact]
    public void Filters_can_use_template_parameters()
    {
        using var env = new TestEnv();
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["qty"] = "2" };
        Assert.Equal(2, Number(Evaluate(env, "m_qty_gte", parameters)));
    }

    // ------------------------------------------------------------ raw SQL metrics

    [Fact]
    public void Sql_metric_returns_a_scalar()
    {
        using var env = new TestEnv();
        var metric = new MetricDefinition
        {
            Id = "m_sql", Name = "SQL 计数", Format = "#,##0",
            Sql = "SELECT COUNT(*) FROM \"ds_test\"",
            SourceIds = { TestEnv.SourceId }
        };

        var result = EvaluateDraft(env, metric);

        Assert.False(result.IsSeries);
        Assert.Equal(3d, Number(result));
        Assert.Equal("3", result.Display);
    }

    [Fact]
    public void Sql_metric_returns_a_series_when_two_columns()
    {
        using var env = new TestEnv();
        var metric = new MetricDefinition
        {
            Id = "m_sql_series", Name = "SQL 分类",
            Sql = "SELECT 类别, COUNT(*) FROM \"ds_test\" GROUP BY 类别",
            SourceIds = { TestEnv.SourceId }
        };

        var result = EvaluateDraft(env, metric);

        Assert.True(result.IsSeries);
        var values = result.Series!.Categories.Zip(result.Series.Values).ToDictionary(x => x.First, x => x.Second);
        Assert.Equal(2d, values["甲"]);
        Assert.Equal(1d, values["乙"]);
    }

    [Fact]
    public void Sql_metric_can_join_sources_and_use_parameters()
    {
        using var env = new TestEnv();
        var metric = new MetricDefinition
        {
            Id = "m_sql_join", Name = "SQL 关联",
            Sql = "SELECT COUNT(*) FROM \"ds_test\" AS t JOIN \"ds_map\" AS m ON t.类别 = m.类别 WHERE t.数量 >= {{p:min}}",
            SourceIds = { TestEnv.SourceId, TestEnv.MapSourceId }
        };

        var result = EvaluateDraft(env, metric, new Dictionary<string, string> { ["min"] = "1" });

        Assert.Equal(2d, Number(result));
    }

    [Fact]
    public void Sql_metric_rejects_non_select_sql()
    {
        using var env = new TestEnv();
        var metric = new MetricDefinition
        {
            Id = "m_sql_bad", Name = "坏 SQL", Sql = "DELETE FROM \"ds_test\"",
            SourceIds = { TestEnv.SourceId }
        };

        Assert.Contains("SELECT", Assert.Throws<InvalidOperationException>(() => EvaluateDraft(env, metric)).Message);
    }

    [Fact]
    public void Sql_metric_requires_a_source()
    {
        using var env = new TestEnv();
        var metric = new MetricDefinition { Id = "m_sql_nosrc", Name = "无源", Sql = "SELECT 1" };

        Assert.Contains("数据源", Assert.Throws<InvalidOperationException>(() => EvaluateDraft(env, metric)).Message);
    }

    [Fact]
    public void Sql_metric_reports_multi_row_scalars()
    {
        using var env = new TestEnv();
        var metric = new MetricDefinition
        {
            Id = "m_sql_rows", Name = "多行", Sql = "SELECT 数量 FROM \"ds_test\"",
            SourceIds = { TestEnv.SourceId }
        };

        Assert.Contains("一行一列", Assert.Throws<InvalidOperationException>(() => EvaluateDraft(env, metric)).Message);
    }

    [Fact]
    public void Custom_id_is_kept_on_the_result()
    {
        using var env = new TestEnv();
        Assert.Equal("m_count", Evaluate(env, "m_count").Id);
    }

    [Fact]
    public void Detects_circular_references()
    {
        using var env = new TestEnv();
        var error = Assert.Throws<InvalidOperationException>(() => Evaluate(env, "m_cycle_a"));
        Assert.Contains("循环", error.Message);
    }

    [Fact]
    public void Missing_metric_throws()
    {
        using var env = new TestEnv();
        Assert.Throws<KeyNotFoundException>(() => Evaluate(env, "m_missing"));
    }

    [Fact]
    public void Evaluates_an_unsaved_definition()
    {
        using var env = new TestEnv();
        var engine = new MetricEngine(env.Store, new XlsxService(env.Files));
        using var db = new DuckDbSession();
        var draft = new MetricDefinition
        {
            Id = "draft", Name = "草稿", SourceId = TestEnv.SourceId, Agg = "max", Field = "数量"
        };

        var result = engine.EvaluateDefinition(draft, db, null);
        Assert.Equal(3, Number(result));
    }

    [Fact]
    public void Enum_parameter_defaults_to_all_and_drops_filter()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_metric_enum", Name = "category", Project = "默认项目", Type = "enum",
            Options = { "甲", "乙" }
        });
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_enum_default", Name = "枚举默认全部", SourceId = TestEnv.SourceId, Agg = "count",
            Filters = { new FilterDefinition { Field = "类别", Operator = "=", Value = "{{p:category}}" } }
        });

        using var db = new DuckDbSession();
        var engine = new MetricEngine(env.Store, new XlsxService(env.Files));

        // 枚举参数未给值且未勾可选：默认值就是「全部」，条件被丢弃
        Assert.Equal(3, Number(engine.Evaluate("m_enum_default", db, null)));
        // 选了值：正常过滤
        Assert.Equal(2, Number(engine.Evaluate("m_enum_default", db,
            new Dictionary<string, string> { ["category"] = "甲" })));
        // 显式传「全部」同样等于不筛选
        Assert.Equal(3, Number(engine.Evaluate("m_enum_default", db,
            new Dictionary<string, string> { ["category"] = "全部" })));
    }

    [Fact]
    public void Optional_parameter_filter_is_skipped_when_empty()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_metric_category", Name = "category", Project = "默认项目", Type = "text", Optional = true
        });
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_optional_filter",
            Name = "可选筛选计数",
            SourceId = TestEnv.SourceId,
            Agg = "count",
            Filters = { new FilterDefinition { Field = "类别", Operator = "=", Value = "{{p:category}}" } }
        });

        using var db = new DuckDbSession();
        var engine = new MetricEngine(env.Store, new XlsxService(env.Files));

        // 全部：可选条件被去掉
        Assert.Equal(3, Number(engine.Evaluate("m_optional_filter", db, null)));
        // 有值：正常过滤
        Assert.Equal(2, Number(engine.Evaluate("m_optional_filter", db,
            new Dictionary<string, string> { ["category"] = "甲" })));
    }
}
