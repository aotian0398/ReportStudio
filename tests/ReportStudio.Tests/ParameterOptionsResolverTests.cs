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

        AssertOptionsEqual(new[] { "甲", "乙" }, options);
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
    public void Options_filter_uses_other_parameters_and_narrows_by_them()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_parent_category", Name = "大类", Project = "默认项目", Type = "enum",
            Options = { "甲", "乙" }
        });
        var resolver = new ParameterOptionsResolver(env.Store, new XlsxService(env.Files));
        var parameter = new ParameterDefinition
        {
            Id = "p_child_category", Name = "小类", Project = "默认项目", Type = "enum",
            OptionsSource = "datasource", OptionsSourceId = "ds_test", OptionsField = "类别",
            OptionsFilterSql = "\"类别\" = {{p:大类}}"
        };

        // 父参数默认「全部」，条件被丢弃，子选项保持全部
        AssertOptionsEqual(new[] { "甲", "乙" }, resolver.Resolve(parameter));
        // 选了父参数后，子选项收窄
        Assert.Equal(new[] { "甲" }, resolver.Resolve(parameter,
            new Dictionary<string, string> { ["大类"] = "甲" }));
    }

    [Fact]
    public void Options_filter_accepts_bare_in_with_multi_select_parent()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_parent_multi", Name = "大类", Project = "默认项目", Type = "enum", Multiple = true,
            Options = { "甲", "乙" }
        });
        var resolver = new ParameterOptionsResolver(env.Store, new XlsxService(env.Files));
        var parameter = new ParameterDefinition
        {
            Id = "p_child_bare_in", Name = "小类", Project = "默认项目", Type = "enum",
            OptionsSource = "datasource", OptionsSourceId = "ds_test", OptionsField = "类别",
            OptionsFilterSql = "类别 in {{p:大类}}"
        };

        Assert.Equal(new[] { "甲" }, resolver.Resolve(parameter,
            new Dictionary<string, string> { ["大类"] = "[\"甲\"]" }));
        AssertOptionsEqual(new[] { "甲", "乙" }, resolver.Resolve(parameter,
            new Dictionary<string, string> { ["大类"] = "[\"甲\",\"乙\"]" }));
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

        AssertOptionsEqual(new[] { "A", "B" }, resolver.Resolve(parameter));
    }

    /// <summary>Option order follows the host culture; assert membership/count instead.</summary>
    private static void AssertOptionsEqual(string[] expected, IEnumerable<string> actual)
    {
        var values = actual.ToList();
        Assert.Equal(expected.Length, values.Count);
        foreach (var item in expected) Assert.Contains(item, values);
    }
}
