using System.Text.Json;
using ReportStudio.Agent;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Security;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public sealed class AgentSkillTests
{
    private sealed class ScriptedClient : IChatCompletionClient
    {
        private readonly Queue<AgentCompletion> _responses;

        public ScriptedClient(params AgentCompletion[] responses) => _responses = new Queue<AgentCompletion>(responses);

        public string Model => "scripted-model";
        public List<List<AgentChatMessage>> Calls { get; } = new();

        public Task<AgentCompletion> CompleteAsync(IReadOnlyList<AgentChatMessage> messages,
            IReadOnlyList<AgentToolSpec> tools, CancellationToken cancellationToken = default, string? sessionId = null)
        {
            Calls.Add(messages.Select(message => new AgentChatMessage
            {
                Role = message.Role,
                Content = message.Content,
                ToolCalls = message.ToolCalls?.ToList(),
                ToolCallId = message.ToolCallId,
                Name = message.Name
            }).ToList());
            return Task.FromResult(_responses.Dequeue());
        }
    }

    private sealed class MemorySkillStore : IAgentSkillStore
    {
        private readonly List<AgentSkill> _items;

        public MemorySkillStore(params AgentSkill[] items) => _items = items.ToList();

        public IReadOnlyList<AgentSkill> List() => _items.ToList();

        public AgentSkill? Get(string id) =>
            _items.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));

        public AgentSkill Save(AgentSkill skill)
        {
            _items.RemoveAll(item => string.Equals(item.Id, skill.Id, StringComparison.OrdinalIgnoreCase));
            _items.Add(skill);
            return skill;
        }

        public bool Delete(string id) =>
            _items.RemoveAll(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    private static AgentToolCatalog Catalog(TestEnv env)
    {
        var security = new RowSecurityContext();
        var xlsx = new XlsxService(env.Files, env.Store, security);
        var metrics = new MetricEngine(env.Store, xlsx);
        var tables = new TableEngine(env.Store, xlsx);
        return new AgentToolCatalog(env.Store, xlsx, metrics, tables);
    }

    private static async Task<AgentToolResult> RunTool(AgentToolCatalog catalog, string name, string json)
    {
        using var document = JsonDocument.Parse(json);
        var tool = catalog.Find(name) ?? throw new InvalidOperationException($"missing tool {name}");
        return await tool.Execute(document.RootElement, CancellationToken.None);
    }

    [Fact]
    public void Json_skill_store_roundtrips_updates_and_deletes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "agent-skills-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonAgentSkillStore(directory);
            Assert.Empty(store.List());

            store.Save(new AgentSkill
            {
                Id = "sk_1", Name = "抢修口径", Project = "抢修项目", Content = "术语说明"
            });
            var loaded = store.Get("sk_1");
            Assert.NotNull(loaded);
            Assert.Equal("抢修口径", loaded!.Name);
            Assert.Equal("抢修项目", loaded.Project);
            Assert.Equal("术语说明", loaded.Content);
            Assert.True(loaded.Enabled);
            Assert.True(File.Exists(Path.Combine(directory, "skills.json")));

            store.Save(new AgentSkill
            {
                Id = "sk_1", Name = "抢修口径 2", Project = "", Content = "更新后", Enabled = false
            });
            var updated = Assert.Single(store.List());
            Assert.Equal("抢修口径 2", updated.Name);
            Assert.Equal("", updated.Project);
            Assert.Equal("更新后", updated.Content);
            Assert.False(updated.Enabled);

            Assert.True(store.Delete("sk_1"));
            Assert.Empty(store.List());
            Assert.False(store.Delete("sk_1"));
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { /* temp files */ }
        }
    }

    [Fact]
    public void Applicable_skills_exclude_disabled_and_project_mismatches()
    {
        var skills = new[]
        {
            new AgentSkill { Id = "a", Name = "A", Project = "抢修项目", Content = "a" },
            new AgentSkill { Id = "b", Name = "B", Project = "", Content = "b" },
            new AgentSkill { Id = "c", Name = "C", Project = "运营监测项目", Content = "c" },
            new AgentSkill { Id = "d", Name = "D", Project = "抢修项目", Content = "d", Enabled = false },
            new AgentSkill { Id = "e", Name = "E", Project = "", Content = "  " },
        };

        var forRepair = AgentSkills.Applicable(skills, "抢修项目").Select(skill => skill.Id).ToList();
        Assert.Equal(new[] { "a", "b" }, forRepair);

        var all = AgentSkills.Applicable(skills, null).Select(skill => skill.Id).OrderBy(id => id).ToList();
        Assert.Equal(new[] { "a", "b", "c" }, all);
    }

    [Fact]
    public void Prompt_includes_project_constraints_and_skill_guidance()
    {
        var prompt = AgentPrompt.Build("抢修项目", new DateTime(2026, 12, 29, 10, 0, 0), null, new[]
        {
            new AgentSkill { Name = "抢修口径", Project = "抢修项目", Content = "「抢修项目」指抢修工单。" }
        });

        Assert.Contains("Current project context: \"抢修项目\"", prompt);
        Assert.Contains("explicit project wins", prompt);
        Assert.Contains("WORKSPACE SKILLS", prompt);
        Assert.Contains("fresh card with its own Save and Cancel buttons", prompt);
        Assert.Contains("抢修口径", prompt);
        Assert.Contains("「抢修项目」指抢修工单。", prompt);
        Assert.DoesNotContain("WORKSPACE SKILLS", AgentPrompt.Build());
    }

    [Fact]
    public async Task Runner_injects_matching_skills_and_filters_tools_to_the_selected_project()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env);
        env.Store.DataSources.Add(new DataSourceDefinition
        {
            Id = "ds_repair", Name = "抢修工单", Project = "抢修项目",
            FilePath = "samples/明细.xlsx", Sheet = "明细", HeaderRow = 1
        });
        var store = new MemorySkillStore(
            new AgentSkill { Id = "s1", Name = "抢修口径", Project = "抢修项目", Content = "ONLY_REPAIR_TERM 定义" },
            new AgentSkill { Id = "s2", Name = "通用口径", Project = "", Content = "GLOBAL_TERM 定义" },
            new AgentSkill { Id = "s3", Name = "运营口径", Project = "运营监测项目", Content = "OTHER_PROJECT_TERM 定义" },
            new AgentSkill { Id = "s4", Name = "停用口径", Project = "抢修项目", Content = "DISABLED_TERM 定义", Enabled = false });
        var client = new ScriptedClient(
            new AgentCompletion
            {
                ToolCalls =
                {
                    new AgentToolCall { Id = "call_1", Name = "list_definitions", Arguments = """{"kind":"datasource"}""" }
                }
            },
            new AgentCompletion { Content = "完成" });
        var runner = new AgentRunner(client, catalog,
            new AgentOptions { Model = "scripted-model", MaxSteps = 3 }, store);

        var result = await runner.RunAsync("抢修项目有多少条工单？", project: "抢修项目");

        Assert.Equal("完成", result.Reply);
        var system = client.Calls[0][0].Content!;
        Assert.Contains("Current project context: \"抢修项目\"", system);
        Assert.Contains("ONLY_REPAIR_TERM", system);
        Assert.Contains("GLOBAL_TERM", system);
        Assert.DoesNotContain("OTHER_PROJECT_TERM", system);
        Assert.DoesNotContain("DISABLED_TERM", system);

        var toolMessage = client.Calls[1].Last(message => message.Role == "tool");
        Assert.Contains("ds_repair", toolMessage.Content);
        Assert.DoesNotContain("ds_test", toolMessage.Content);

        // The project scope is restored after the turn, so an unscoped tool call sees everything.
        var unscoped = await RunTool(catalog, "list_definitions", """{"kind":"datasource"}""");
        Assert.Contains("ds_test", unscoped.Content);
        Assert.Contains("ds_repair", unscoped.Content);
    }

    [Fact]
    public async Task Catalog_scopes_default_discovery_and_name_lookup_to_the_selected_project()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env);
        env.Store.DataSources.Add(new DataSourceDefinition
        {
            Id = "ds_other_project", Name = "抢修明细", Project = "抢修项目",
            FilePath = "samples/明细.xlsx", Sheet = "明细", HeaderRow = 1
        });
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_default_name", Name = "同名指标", Project = "测试项目", SourceId = TestEnv.SourceId, Agg = "count"
        });
        env.Store.Metrics.Add(new MetricDefinition
        {
            Id = "m_repair_name", Name = "同名指标", Project = "抢修项目", SourceId = TestEnv.SourceId, Agg = "count"
        });

        using (catalog.UseProject("抢修项目"))
        {
            var scoped = await RunTool(catalog, "list_definitions", """{"kind":"datasource"}""");
            Assert.Contains("ds_other_project", scoped.Content);
            Assert.DoesNotContain("ds_test", scoped.Content);

            var explicitProject = await RunTool(catalog, "list_definitions",
                """{"kind":"datasource","project":"测试项目"}""");
            Assert.Contains("ds_test", explicitProject.Content);
            Assert.DoesNotContain("ds_other_project", explicitProject.Content);

            var preferred = await RunTool(catalog, "evaluate_metric", """{"id":"同名指标"}""");
            Assert.Contains("m_repair_name", preferred.Content);
        }

        var all = await RunTool(catalog, "list_definitions", """{"kind":"datasource"}""");
        Assert.Contains("ds_test", all.Content);
        Assert.Contains("ds_other_project", all.Content);

        var fallback = await RunTool(catalog, "evaluate_metric", """{"id":"同名指标"}""");
        Assert.Contains("m_default_name", fallback.Content);
    }
}
