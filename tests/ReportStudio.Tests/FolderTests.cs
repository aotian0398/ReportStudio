using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Folders are grouping labels inside a project, so moving / renaming is a bulk rewrite of the
/// definition's Folder field rather than a separate record to keep in sync.
/// </summary>
public class FolderTests
{
    private static void Seed(TestEnv env)
    {
        env.Store.Save(new MetricDefinition { Id = "m_a", Name = "甲", Project = "文件夹项目" });
        env.Store.Save(new MetricDefinition { Id = "m_b", Name = "乙", Project = "文件夹项目" });
        env.Store.Save(new MetricDefinition { Id = "m_c", Name = "丙", Project = "另一个项目" });
        env.Store.Save(new TableDefinition { Id = "tbl_a", Name = "表甲", Project = "文件夹项目" });
    }

    [Fact]
    public void Moving_a_definition_into_a_folder_is_persisted()
    {
        using var env = new TestEnv();
        Seed(env);

        Assert.True(env.Store.SetFolder(DefinitionKind.Metric, "m_a", " 指标 "));
        Assert.Equal("指标", env.Store.Metrics.Single(item => item.Id == "m_a").Folder);

        // Reload from disk: the folder survives the round trip.
        var reopened = new ReportStore(env.Paths);
        Assert.Equal("指标", reopened.Metrics.Single(item => item.Id == "m_a").Folder);
    }

    [Fact]
    public void An_empty_name_clears_the_folder()
    {
        using var env = new TestEnv();
        Seed(env);
        env.Store.SetFolder(DefinitionKind.Metric, "m_a", "指标");

        Assert.True(env.Store.SetFolder(DefinitionKind.Metric, "m_a", "  "));
        Assert.Null(env.Store.Metrics.Single(item => item.Id == "m_a").Folder);
    }

    [Fact]
    public void Folder_names_are_sanitised_and_limited()
    {
        using var env = new TestEnv();
        Seed(env);

        env.Store.SetFolder(DefinitionKind.Metric, "m_a", "a/b\\c");
        Assert.Equal("a-b-c", env.Store.Metrics.Single(item => item.Id == "m_a").Folder);

        env.Store.SetFolder(DefinitionKind.Metric, "m_a", new string('长', 60));
        Assert.Equal(40, env.Store.Metrics.Single(item => item.Id == "m_a").Folder!.Length);
    }

    [Fact]
    public void Moving_an_unknown_definition_reports_false()
    {
        using var env = new TestEnv();
        Seed(env);

        Assert.False(env.Store.SetFolder(DefinitionKind.Metric, "m_missing", "指标"));
    }

    [Fact]
    public void Renaming_a_folder_moves_every_definition_of_that_kind_and_project()
    {
        using var env = new TestEnv();
        Seed(env);
        env.Store.SetFolder(DefinitionKind.Metric, "m_a", "旧");
        env.Store.SetFolder(DefinitionKind.Metric, "m_b", "旧");
        env.Store.SetFolder(DefinitionKind.Metric, "m_c", "旧");   // other project
        env.Store.SetFolder(DefinitionKind.Table, "tbl_a", "旧");  // other kind

        var moved = env.Store.RenameFolder(DefinitionKind.Metric, "文件夹项目", "旧", "新");

        Assert.Equal(2, moved);
        Assert.Equal("新", env.Store.Metrics.Single(item => item.Id == "m_a").Folder);
        Assert.Equal("新", env.Store.Metrics.Single(item => item.Id == "m_b").Folder);
        Assert.Equal("旧", env.Store.Metrics.Single(item => item.Id == "m_c").Folder);
        Assert.Equal("旧", env.Store.Tables.Single(item => item.Id == "tbl_a").Folder);
    }

    [Fact]
    public void Renaming_to_an_existing_folder_merges_them()
    {
        using var env = new TestEnv();
        Seed(env);
        env.Store.SetFolder(DefinitionKind.Metric, "m_a", "甲组");
        env.Store.SetFolder(DefinitionKind.Metric, "m_b", "乙组");

        env.Store.RenameFolder(DefinitionKind.Metric, "文件夹项目", "乙组", "甲组");

        Assert.Equal(2, env.Store.Folders().Single(folder =>
            folder.Kind == "metric" && folder.Project == "文件夹项目" && folder.Name == "甲组").Count);
    }

    [Fact]
    public void Clearing_a_folder_keeps_the_definitions()
    {
        using var env = new TestEnv();
        Seed(env);
        env.Store.SetFolder(DefinitionKind.Metric, "m_a", "指标");

        var moved = env.Store.RenameFolder(DefinitionKind.Metric, "文件夹项目", "指标", "");

        Assert.Equal(1, moved);
        Assert.Null(env.Store.Metrics.Single(item => item.Id == "m_a").Folder);
        Assert.NotNull(env.Store.Metrics.SingleOrDefault(item => item.Id == "m_a"));
    }

    [Fact]
    public void The_folder_summary_counts_each_bucket()
    {
        using var env = new TestEnv();
        Seed(env);
        env.Store.SetFolder(DefinitionKind.Metric, "m_a", "指标");
        env.Store.SetFolder(DefinitionKind.Metric, "m_b", "指标");

        var folders = env.Store.Folders();

        var group = folders.Single(folder => folder.Kind == "metric" && folder.Project == "文件夹项目" && folder.Name == "指标");
        Assert.Equal(2, group.Count);

        // Unfiled definitions still show up as their own bucket (name = "").
        Assert.Equal(1, folders.Single(folder =>
            folder.Kind == "metric" && folder.Project == "另一个项目" && folder.Name == "").Count);
        Assert.Equal(1, folders.Single(folder =>
            folder.Kind == "table" && folder.Project == "文件夹项目" && folder.Name == "").Count);
        Assert.DoesNotContain(folders, folder =>
            folder.Kind == "metric" && folder.Project == "文件夹项目" && folder.Name == "");
    }
}
