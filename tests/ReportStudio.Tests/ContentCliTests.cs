using System.Text.Json;
using ReportStudio.Cli;
using Xunit;

namespace ReportStudio.Tests;

public sealed class ContentCliTests : IDisposable
{
    private readonly string _root;

    public ContentCliTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "cli", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    private const string ValidDatasource = """
        {"id":"ds_orders","name":"订单","type":"mysql","connectionString":"Server=db;Uid=ro;Pwd=x;","table":"orders","description":"订单明细"}
        """;

    private const string ValidMetric = """
        {"id":"m_total","name":"订单总额","sourceId":"ds_orders","agg":"sum","field":"amount","description":"按金额求和"}
        """;

    private const string ValidDashboard = """
        {"id":"d_main","name":"经营看板","description":"核心指标","canvases":[{"id":"c1","name":"画布 1","cards":[{"id":"k1","type":"chart","chartType":"bar","metricId":"m_total","x":0,"y":0,"w":300,"h":200}]}]}
        """;

    private static ContentBundle ValidBundle() => new()
    {
        Name = "valid",
        Datasources = { JsonSerializer.Deserialize<ReportStudio.Models.DataSourceDefinition>(ValidDatasource, ContentBundle.JsonOptions)! },
        Metrics = { JsonSerializer.Deserialize<ReportStudio.Models.MetricDefinition>(ValidMetric, ContentBundle.JsonOptions)! },
        Dashboards = { JsonSerializer.Deserialize<ReportStudio.Models.DashboardDefinition>(ValidDashboard, ContentBundle.JsonOptions)! }
    };

    private string WriteBundle(string name, string json)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "content.json"), json);
        return dir;
    }

    // ---------------------------------------------------------------- loader

    [Fact]
    public void Loader_reads_manifest_and_per_kind_files()
    {
        var dir = Path.Combine(_root, "pack");
        Directory.CreateDirectory(Path.Combine(dir, "datasources"));
        Directory.CreateDirectory(Path.Combine(dir, "metrics"));
        Directory.CreateDirectory(Path.Combine(dir, "dashboards"));
        File.WriteAllText(Path.Combine(dir, "content.json"), """
            {
              "name": "sales",
              "description": "销售内容包",
              "parameters": [
                { "id": "p_period", "name": "period", "type": "text", "project": "销售" }
              ]
            }
            """);
        File.WriteAllText(Path.Combine(dir, "datasources", "ds_orders.json"), ValidDatasource);
        File.WriteAllText(Path.Combine(dir, "metrics", "all.json"), "[" + ValidMetric + "]");
        File.WriteAllText(Path.Combine(dir, "dashboards", "d_main.json"), ValidDashboard);

        var bundle = ContentBundle.Load(dir);

        Assert.Equal("sales", bundle.Name);
        Assert.Equal("销售内容包", bundle.Description);
        Assert.Equal("p_period", Assert.Single(bundle.Parameters).Id);
        Assert.Equal("ds_orders", Assert.Single(bundle.Datasources).Id);
        Assert.Equal("m_total", Assert.Single(bundle.Metrics).Id);
        Assert.Equal("d_main", Assert.Single(bundle.Dashboards).Id);
        Assert.Equal(4, bundle.Count);
        Assert.EndsWith("ds_orders.json", bundle.SourceFiles["datasource|ds_orders"]);
        Assert.EndsWith("all.json", bundle.SourceFiles["metric|m_total"]);
    }

    [Fact]
    public void Loader_reads_single_definition_documents_by_kind()
    {
        var file = Path.Combine(_root, "single.json");
        File.WriteAllText(file, """{"kind":"metric","id":"m_one","name":"单度量","sourceId":"ds_orders","agg":"count","project":"默认项目"}""");

        var bundle = ContentBundle.Load(file);

        Assert.Equal("m_one", Assert.Single(bundle.Metrics).Id);
        Assert.Throws<FileNotFoundException>(() => ContentBundle.Load(Path.Combine(_root, "missing.json")));
        var bad = Path.Combine(_root, "bad.json");
        File.WriteAllText(bad, "[1,2,3]");
        Assert.Throws<InvalidDataException>(() => ContentBundle.Load(bad));
    }

    // ---------------------------------------------------------------- validation

    [Fact]
    public void Valid_bundle_has_no_errors()
    {
        var result = ContentValidator.Validate(ValidBundle());
        Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Issues));
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validation_reports_structural_reference_and_sql_errors()
    {
        var bundle = ValidBundle();
        bundle.Datasources.Add(new ReportStudio.Models.DataSourceDefinition
        {
            Id = "ds_bad_type", Name = "未知类型", Type = "bogus", ConnectionString = "x", Table = "t"
        });
        bundle.Datasources.Add(new ReportStudio.Models.DataSourceDefinition
        {
            Id = "ds_derived_bad", Name = "派生缺SQL", Type = "derived"
        });
        bundle.Datasources.Add(new ReportStudio.Models.DataSourceDefinition
        {
            Id = "ds_unsafe_sql", Name = "危险 SQL", Type = "mysql", ConnectionString = "x", DbSql = "DELETE FROM orders",
        });
        bundle.Datasources.Add(new ReportStudio.Models.DataSourceDefinition
        {
            Id = "ds_bad_rls", Name = "非法 RLS", Type = "mysql", ConnectionString = "x", Table = "orders",
            RowSecurity = new List<ReportStudio.Models.RowSecurityRule>
            {
                new() { Name = "bad", Clause = "\"a\" = 'x'; DROP TABLE t" }
            }
        });
        bundle.Metrics.Add(new ReportStudio.Models.MetricDefinition { Id = "m_total", Name = "重复", SourceId = "ds_orders", Agg = "sum", Field = "amount" });
        bundle.Metrics.Add(new ReportStudio.Models.MetricDefinition { Id = "m_no_source", Name = "缺来源", Agg = "count" });
        bundle.Metrics.Add(new ReportStudio.Models.MetricDefinition { Id = "m_no_field", Name = "缺字段", SourceId = "ds_orders", Agg = "sum" });
        bundle.Metrics.Add(new ReportStudio.Models.MetricDefinition { Id = "m_bad_agg", Name = "未知聚合", SourceId = "ds_orders", Agg = "median", Field = "amount" });
        bundle.Dashboards[0].Canvases[0].Cards.Add(new ReportStudio.Models.DashboardCard { Id = "k2", Type = "chart", ChartType = "column" });
        bundle.Dashboards[0].Canvases[0].Cards.Add(new ReportStudio.Models.DashboardCard { Id = "k_param", Type = "param", ChartType = "bar" });
        bundle.Dashboards[0].Canvases[0].Cards.Add(new ReportStudio.Models.DashboardCard { Id = "k_weird", Type = "unknown", ChartType = "no-such-chart" });

        var result = ContentValidator.Validate(bundle);

        var codes = result.Issues.Where(item => item.Severity == "error").Select(item => item.Code).ToList();
        Assert.Contains("unknown-type", codes);
        Assert.Contains("missing-source", codes);
        Assert.Contains("missing-sql", codes);
        Assert.Contains("sql", codes);
        Assert.Contains("rls", codes);
        Assert.Contains("duplicate-id", codes);
        Assert.Contains("missing-field", codes);
        Assert.Contains("unknown-agg", codes);
        Assert.Contains("missing-param", codes);
        Assert.Contains("card-type", codes);
        Assert.Contains(result.Issues, item => item.Code == "chart-type-fallback" && item.Severity == "warning");
        // Compatibility layer canonicalised the legacy alias and the unknown chart type.
        Assert.Equal("bar", bundle.Dashboards[0].Canvases[0].Cards.Single(card => card.Id == "k2").ChartType);
    }

    [Fact]
    public void External_references_are_warnings_not_errors()
    {
        var bundle = new ContentBundle
        {
            Metrics =
            {
                new ReportStudio.Models.MetricDefinition
                {
                    Id = "m_ext", Name = "外部来源", SourceId = "ds_existing", Agg = "count"
                }
            }
        };
        var result = ContentValidator.Validate(bundle);
        Assert.False(result.HasErrors);
        Assert.Contains(result.Warnings, item => item.Code == "external-ref");
    }

    // ---------------------------------------------------------------- lint

    [Fact]
    public void Lint_reports_quality_warnings()
    {
        var bundle = ValidBundle();
        bundle.Datasources.Add(new ReportStudio.Models.DataSourceDefinition
        {
            Id = "ds_unused", Name = "订单", Type = "mysql",
            ConnectionString = "Server=db;Uid=ro;Pwd=x;", Table = "orders"
        });
        bundle.Dashboards[0].Width = 400;
        bundle.Dashboards[0].Height = 300;
        bundle.Dashboards[0].Canvases[0].Cards.Add(new ReportStudio.Models.DashboardCard
        {
            Id = "k_pie", Type = "chart", ChartType = "pie", MetricId = "m_total", MetricIds = new List<string> { "m_total" },
            X = 250, Y = 150, W = 300, H = 200
        });
        bundle.Dashboards[0].Canvases[0].Cards.Add(new ReportStudio.Models.DashboardCard
        {
            Id = "k_scatter", Type = "chart", ChartType = "scatter", X = 500, Y = 0, W = 100, H = 100
        });

        var result = ContentLinter.Lint(bundle);

        var codes = result.Issues.Select(item => item.Code).ToList();
        Assert.Contains("missing-description", codes);
        Assert.Contains("duplicate-name", codes);
        Assert.Contains("embedded-credentials", codes);
        Assert.Contains("unused-datasource", codes);
        Assert.Contains("chart-capability", codes);
        Assert.Contains("card-out-of-bounds", codes);
        Assert.Contains("card-overlap", codes);
        Assert.False(result.HasErrors);
    }

    // ---------------------------------------------------------------- CLI entry point

    [Fact]
    public async Task Cli_validate_and_lint_set_exit_codes()
    {
        var valid = WriteBundle("valid", """
            {
              "datasources": [
                {"id":"ds_orders","name":"订单","type":"mysql","connectionString":"Server=db;Uid=ro;Pwd=x;","table":"orders","description":"订单明细"}
              ],
              "metrics": [
                {"id":"m_total","name":"订单总额","sourceId":"ds_orders","agg":"sum","field":"amount","description":"按金额求和"}
              ],
              "dashboards": [
                {"id":"d_main","name":"经营看板","description":"核心指标","canvases":[{"id":"c1","name":"画布 1","cards":[{"id":"k1","type":"chart","chartType":"bar","metricId":"m_total","x":0,"y":0,"w":300,"h":200}]}]}
              ]
            }
            """);
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await CliApp.RunAsync(new[] { "validate", valid }, output, error));
        Assert.Contains("校验通过", output.ToString());

        output = new StringWriter();
        Assert.Equal(0, await CliApp.RunAsync(new[] { "lint", valid }, output, new StringWriter()));
        output = new StringWriter();
        Assert.Equal(1, await CliApp.RunAsync(new[] { "lint", valid, "--strict" }, output, new StringWriter()));
        Assert.Contains("--strict", output.ToString());

        var invalid = WriteBundle("invalid", """{"metrics":[{"id":"m_bad","name":"坏度量","sourceId":"ds_missing","agg":"sum"}]}""");
        output = new StringWriter();
        Assert.Equal(1, await CliApp.RunAsync(new[] { "validate", invalid }, output, new StringWriter()));
        Assert.Contains("校验失败", output.ToString());

        output = new StringWriter();
        Assert.Equal(0, await CliApp.RunAsync(new[] { "help" }, output, new StringWriter()));
        Assert.Contains("content-as-code", output.ToString());
        Assert.Equal(2, await CliApp.RunAsync(new[] { "nope" }, new StringWriter(), new StringWriter()));
        Assert.Equal(2, await CliApp.RunAsync(new[] { "validate" }, new StringWriter(), new StringWriter()));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }
}
