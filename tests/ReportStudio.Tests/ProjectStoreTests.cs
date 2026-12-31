using ReportStudio.Data;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Projects: registered from existing names (zero-rewrite), auto-created on save, renamed in one
/// step (definitions follow), deleted by moving content to the default project.
/// </summary>
public sealed class ProjectStoreTests : IDisposable
{
    private readonly TestEnv _env;

    public ProjectStoreTests() => _env = new TestEnv();

    private DataSourceDefinition Source(string id, string project) => new()
    {
        Id = id,
        Name = id,
        Project = project,
        FilePath = "samples/测试明细.xlsx",
        Sheet = "明细"
    };

    [Fact]
    public void Existing_project_names_are_registered_on_load()
    {
        _env.Store.Save(Source("ds_project_a", "项目A"));

        // A fresh store reads the same tenant directory back.
        var reopened = new Storage.ReportStore(_env.Paths);

        Assert.Contains(reopened.Projects, project => project.Id == "项目A");
        Assert.Contains(reopened.Projects, project => project.Id == ProjectDefaults.DefaultName);
        Assert.Contains("项目A", reopened.ProjectNames());
    }

    [Fact]
    public void Saving_a_definition_auto_creates_its_project()
    {
        _env.Store.Save(Source("ds_new_project", "临时项目"));

        var project = Assert.Single(_env.Store.Projects, item => item.Id == "临时项目");
        Assert.Equal("临时项目", project.Name);
        Assert.Equal(1, project.Version);
    }

    [Fact]
    public void Project_names_are_matched_ignoring_case_and_spaces()
    {
        _env.Store.Save(Source("ds_case", "  设备巡检 "));
        _env.Store.Save(Source("ds_case2", "设备巡检"));

        Assert.Single(_env.Store.Projects, item => item.Name == "设备巡检");
    }

    [Fact]
    public void Summaries_count_content_per_kind()
    {
        _env.Store.Save(Source("ds_summary_1", "统计项目"));
        _env.Store.Save(Source("ds_summary_2", "统计项目"));
        _env.Store.Save(new TableDefinition
        {
            Id = "tbl_summary", Name = "统计表", Project = "统计项目", SourceId = "ds_summary_1",
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        });

        var summary = _env.Store.ProjectSummaries().Single(project => project.Id == "统计项目");

        Assert.Equal(2, summary.Datasources);
        Assert.Equal(1, summary.Tables);
        Assert.Equal(0, summary.Metrics);
        Assert.Equal(3, summary.Total);
    }

    [Fact]
    public void Summary_total_excludes_connection_profiles_when_no_connection_category_is_shown()
    {
        _env.Store.Save(Source("ds_total_conn", "统计项目"));
        _env.Store.Save(new DatabaseConnection
        {
            Id = "conn_total", Name = "共享连接", Type = "sqlite", Project = "统计项目", FilePath = "samples/test.db"
        });

        var summary = _env.Store.ProjectSummaries().Single(project => project.Id == "统计项目");

        Assert.Equal(1, summary.Datasources);
        Assert.Equal(1, summary.Connections);
        Assert.Equal(1, summary.Total);
    }

    [Fact]
    public void Renaming_a_project_moves_its_definitions()
    {
        _env.Store.Save(Source("ds_rename", "旧项目"));

        _env.Store.Save(new ProjectDefinition { Id = "旧项目", Name = "新项目", Description = "改名" });

        Assert.DoesNotContain(_env.Store.Projects, project => project.Id == "旧项目");
        Assert.Contains(_env.Store.Projects, project => project.Id == "新项目");
        Assert.Equal("新项目", _env.Store.DataSources.Single(d => d.Id == "ds_rename").Project);

        // Reopening the store must not resurrect the old project.
        var reopened = new Storage.ReportStore(_env.Paths);
        Assert.DoesNotContain(reopened.Projects, project => project.Id == "旧项目");
        Assert.Equal("新项目", reopened.DataSources.Single(d => d.Id == "ds_rename").Project);
    }

    [Fact]
    public void Deleting_a_project_moves_content_to_the_default_project()
    {
        _env.Store.Save(Source("ds_delete", "待删除项目"));
        Assert.True(_env.Store.DeleteProject("待删除项目"));

        Assert.DoesNotContain(_env.Store.Projects, project => project.Id == "待删除项目");
        Assert.Equal(ProjectDefaults.DefaultName, _env.Store.DataSources.Single(d => d.Id == "ds_delete").Project);

        var reopened = new Storage.ReportStore(_env.Paths);
        Assert.DoesNotContain(reopened.Projects, project => project.Id == "待删除项目");
        Assert.Equal(ProjectDefaults.DefaultName, reopened.DataSources.Single(d => d.Id == "ds_delete").Project);
    }

    [Fact]
    public void The_default_project_cannot_be_deleted()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            _env.Store.DeleteProject(ProjectDefaults.DefaultName));

        Assert.Contains("默认项目不能删除", error.Message);
        Assert.Contains(_env.Store.Projects, project => project.Id == ProjectDefaults.DefaultName);
    }

    [Fact]
    public void Renaming_onto_an_existing_name_is_rejected()
    {
        _env.Store.Save(new ProjectDefinition { Name = "项目甲" });
        _env.Store.Save(new ProjectDefinition { Name = "项目乙" });

        var error = Assert.Throws<InvalidOperationException>(() =>
            _env.Store.Save(new ProjectDefinition { Id = "项目乙", Name = "项目甲" }));

        Assert.Contains("已存在", error.Message);
        Assert.Contains(_env.Store.Projects, project => project.Id == "项目乙");
    }

    [Fact]
    public void Creating_the_same_project_twice_is_idempotent()
    {
        var first = _env.Store.Save(new ProjectDefinition { Name = "幂等项目" });
        var second = _env.Store.Save(new ProjectDefinition { Name = "幂等项目" });

        Assert.Equal(first.Id, second.Id);
        Assert.Single(_env.Store.Projects, project => project.Id == "幂等项目");
    }

    [Fact]
    public void Project_parameters_are_scoped_and_follow_a_rename()
    {
        _env.Store.Save(new ProjectDefinition { Name = "参数项目" });
        var parameter = _env.Store.Save(new ParameterDefinition
        {
            Id = "p_min", Name = "min", Project = "参数项目", Type = "number", DefaultValue = "2"
        });

        Assert.Single(_env.Store.ProjectParameters("参数项目"));
        Assert.Equal("number", _env.Store.ParameterTypes("参数项目")["min"]);
        Assert.Empty(_env.Store.ProjectParameters("默认项目"));

        _env.Store.Save(new ProjectDefinition { Id = "参数项目", Name = "参数项目2" });
        Assert.Equal("参数项目2", _env.Store.Parameters.Single(p => p.Id == parameter.Id).Project);

        Assert.True(_env.Store.DeleteParameter(parameter.Id));
        Assert.Empty(_env.Store.Parameters);
    }

    [Fact]
    public void A_definition_with_the_same_project_name_keeps_one_project()
    {
        _env.Store.Save(Source("ds_same_name", "同名项目"));
        var before = _env.Store.Projects.Count;

        _env.Store.Save(Source("ds_same_name_2", "同名项目"));

        Assert.Equal(before, _env.Store.Projects.Count);
    }

    public void Dispose() => _env.Dispose();
}
