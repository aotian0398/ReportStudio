using Xunit;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Parameters;

namespace ReportStudio.Tests;

public class ParameterOptionsResolverTests
{
    [Fact]
    public void Resolves_distinct_sorted_values_of_a_datasource_column()
    {
        using var env = new TestEnv();
        var resolver = new ParameterOptionsResolver(env.Store, new XlsxService(env.Files));
        var parameter = new ParameterDefinition
        {
            Id = "p_options",
            Name = "类别",
            Project = "默认项目",
            Type = "enum",
            OptionsSource = "datasource",
            OptionsSourceId = "ds_test",
            OptionsField = "类别"
        };

        var options = resolver.Resolve(parameter);

        Assert.Equal(new[] { "甲", "乙" }, options.OrderBy(v => v, StringComparer.CurrentCulture));
    }

    [Fact]
    public void Sorts_numbers_numerically_and_applies_the_limit()
    {
        using var env = new TestEnv();
        var resolver = new ParameterOptionsResolver(env.Store, new XlsxService(env.Files));

        var numbers = resolver.Resolve("ds_test", "数量", 2, "默认项目");
        Assert.Equal(new[] { "1", "2" }, numbers);

        var duplicated = resolver.Resolve("ds_test", "类别", 200, "默认项目");
        Assert.Equal(2, duplicated.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Unknown_column_or_datasource_is_reported()
    {
        using var env = new TestEnv();
        var resolver = new ParameterOptionsResolver(env.Store, new XlsxService(env.Files));

        Assert.Contains("不存在列", Assert.Throws<InvalidOperationException>(() =>
            resolver.Resolve("ds_test", "不存在", 10, "默认项目")).Message);

        Assert.Contains("数据源不存在", Assert.Throws<InvalidOperationException>(() =>
            resolver.Resolve("ds_missing", "类别", 10, "默认项目")).Message);
    }

    [Fact]
    public void Manual_parameters_keep_their_configured_options()
    {
        using var env = new TestEnv();
        var resolver = new ParameterOptionsResolver(env.Store, new XlsxService(env.Files));
        var parameter = new ParameterDefinition
        {
            Id = "p_manual",
            Name = "手工",
            Type = "enum",
            Options = { "A", "B" }
        };

        Assert.Equal(new[] { "A", "B" }, resolver.Resolve(parameter));
    }
}
