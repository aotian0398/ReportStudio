using ReportStudio.Models;
using ReportStudio.Storage;
using Xunit;

namespace ReportStudio.Tests;

public class ReportStoreTests
{
    [Fact]
    public void Templates_without_a_project_are_normalized_on_load()
    {
        using var env = new TestEnv();
        File.WriteAllText(
            Path.Combine(env.Paths.DataDir, "templates.json"),
            """[{"id":"tpl_old","name":"旧模板","fileName":"tpl_old.docx","size":1}]""");

        var store = new ReportStore(env.Paths);

        var template = Assert.Single(store.Templates);
        Assert.Equal(ProjectDefaults.DefaultName, template.Project);
        Assert.Contains(ProjectDefaults.DefaultName, store.ProjectNames());
    }

    [Fact]
    public void Tables_round_trip_through_json()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_rt",
            Name = "类别汇总",
            Project = "设备巡检",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            Columns = { new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" } },
            OrderBy = "送检数",
            Descending = true,
            Limit = 5
        });
        env.Store.SaveAll();

        var reloaded = new ReportStore(env.Paths);

        var table = Assert.Single(reloaded.Tables);
        Assert.Equal("设备巡检", table.Project);
        Assert.True(table.IsGrouped);
        Assert.True(table.Descending);
        Assert.Equal(5, table.Limit);
        Assert.Equal("送检数", Assert.Single(table.Columns).Name);
        Assert.Contains("设备巡检", reloaded.ProjectNames());
    }

    [Fact]
    public void Template_projects_round_trip_through_json()
    {
        using var env = new TestEnv();
        env.Store.Templates.Add(new TemplateDefinition
        {
            Id = "tpl_keep",
            Name = "巡检模板",
            Project = "设备巡检",
            FileName = "tpl_keep.docx"
        });
        env.Store.SaveAll();

        var reloaded = new ReportStore(env.Paths);

        var template = Assert.Single(reloaded.Templates);
        Assert.Equal("设备巡检", template.Project);
        Assert.Contains("设备巡检", reloaded.ProjectNames());
        Assert.Contains("测试项目", reloaded.ProjectNames());
    }

    [Theory]
    [InlineData(null, ProjectDefaults.DefaultName)]
    [InlineData("   ", ProjectDefaults.DefaultName)]
    [InlineData("  巡检  ", "巡检")]
    public void Normalize_trims_and_falls_back(string? input, string expected) =>
        Assert.Equal(expected, ProjectDefaults.Normalize(input));

    [Fact]
    public void Normalize_caps_long_names_at_40_characters() =>
        Assert.Equal(40, ProjectDefaults.Normalize(new string('项', 60)).Length);
}
