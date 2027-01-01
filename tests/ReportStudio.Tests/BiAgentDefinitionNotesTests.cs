using System.Text.Json;
using ReportStudio.BiAgent;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Saved metric / table / datasource definitions are mirrored into the knowledge folder as
/// read-only Markdown notes and reconciled before every knowledge sync.
/// </summary>
public class BiAgentDefinitionNotesTests
{
    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static string MetricJson(string id, string name, string extra = "") =>
        "{\"kind\":\"metric\",\"definition\":{\"id\":\"" + id + "\",\"name\":\"" + name +
        "\",\"project\":\"默认项目\",\"sourceId\":\"ds_orders\",\"agg\":\"sum\",\"field\":\"amount\"" + extra + "}}";

    private static string MirrorPath(string root, params string[] parts) =>
        Path.Combine(new[] { root, "knowledge", "notes", "definitions" }.Concat(parts).ToArray());

    [Fact]
    public async Task Saved_definitions_are_mirrored_into_knowledge_base_and_reconciled()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var dbPath = BiAgentTestKit.CreateSalesDatabase(root);
            var embedding = new FakeEmbeddingClient();
            var workspace = BiWorkspace.Open(root, new BiConfig(), embeddingClient: embedding);
            workspace.Store.Save(new DatabaseConnection { Id = "sales", Name = "销售库", Type = "sqlite", FilePath = dbPath });
            var addDs = await BiAgentTestKit.CallWorkspaceTool(workspace, "add_datasource",
                """{"connection":"sales","table":"orders","id":"ds_orders","name":"订单明细"}""");
            Assert.True(addDs.Ok, addDs.Content);

            var applier = new ArtifactApplier(workspace);
            var metricDraft = await BiAgentTestKit.CallWorkspaceTool(workspace, "draft_definition",
                MetricJson("m_total", "总金额", ",\"format\":\"#,##0\""));
            Assert.True(metricDraft.Ok, metricDraft.Content);
            Assert.Equal("saved", applier.Apply(metricDraft).Single().Action);

            var metricFile = MirrorPath(root, "metrics", "m_total.md");
            Assert.True(File.Exists(metricFile));
            var metricText = File.ReadAllText(metricFile);
            Assert.Contains("<!-- biagent:definition kind=metric id=m_total -->", metricText);
            Assert.Contains("# 度量：总金额", metricText);
            Assert.Contains("sum(amount)", metricText);
            Assert.Contains("订单明细", metricText);
            Assert.Contains("#,##0", metricText);

            // Updating the metric overwrites the same mirror file (no duplicates) and refreshes calibers.
            var updatedDraft = await BiAgentTestKit.CallWorkspaceTool(workspace, "draft_definition",
                MetricJson("m_total", "销售总额",
                    ",\"description\":\"含税订单金额之和\",\"filters\":[{\"field\":\"region\",\"operator\":\"=\",\"value\":\"华东\"}]"));
            Assert.True(updatedDraft.Ok, updatedDraft.Content);
            Assert.Equal("saved", applier.Apply(updatedDraft).Single().Action);
            metricText = File.ReadAllText(metricFile);
            Assert.Contains("# 度量：销售总额", metricText);
            Assert.Contains("含税订单金额之和", metricText);
            Assert.Contains("region = 华东", metricText);
            Assert.DoesNotContain("# 度量：总金额", metricText);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(metricFile)!));

            // Derived metrics list the referenced metric names and ids.
            var derivedDraft = await BiAgentTestKit.CallWorkspaceTool(workspace, "draft_definition",
                """{"kind":"metric","definition":{"id":"m_double","name":"翻倍金额","project":"默认项目","expression":"[m_total] * 2"}}""");
            Assert.True(derivedDraft.Ok, derivedDraft.Content);
            Assert.Equal("saved", applier.Apply(derivedDraft).Single().Action);
            var derivedFile = MirrorPath(root, "metrics", "m_double.md");
            Assert.True(File.Exists(derivedFile));
            var derivedText = File.ReadAllText(derivedFile);
            Assert.Contains("派生度量", derivedText);
            Assert.Contains("[m_total] * 2", derivedText);
            Assert.Contains("销售总额（`m_total`）", derivedText);

            // Table definitions are mirrored with columns, grouping and filters.
            workspace.Store.Save(new TableDefinition
            {
                Id = "t_region",
                Name = "区域销售表",
                Project = "默认项目",
                SourceId = "ds_orders",
                GroupBy = "region",
                Columns =
                {
                    new TableColumn { Name = "区域", Kind = "field", Field = "region" },
                    new TableColumn { Name = "销售额", Kind = "agg", Agg = "sum", Field = "amount" }
                },
                Filters = { new FilterDefinition { Field = "channel", Operator = "=", Value = "线上" } }
            });
            var tableFile = MirrorPath(root, "tables", "t_region.md");
            Assert.True(workspace.Notes.SyncOne("table", "t_region"));
            Assert.True(File.Exists(tableFile));
            var tableText = File.ReadAllText(tableFile);
            Assert.Contains("# 表格：区域销售表", tableText);
            Assert.Contains("sum(amount)", tableText);
            Assert.Contains("分组字段：`region`", tableText);
            Assert.Contains("channel = 线上", tableText);

            // Datasource mirrors never expose connection strings, passwords or file paths.
            workspace.Store.Save(new DataSourceDefinition
            {
                Id = "ds_secret",
                Name = "机密库",
                Type = "mysql",
                Table = "payments",
                ConnectionString = "Server=db.internal;User=root;Password=supersecret;Database=fin",
                FilePath = "C:\\secret\\local.db"
            });
            // A user note outside the managed folder must survive reconciliation.
            BiAgentTestKit.WriteKnowledge(root, "notes/user-note.md", "# 人工笔记\n\n月报默认取最新完整自然月。\n");

            Assert.True(await workspace.Knowledge.SyncAsync());
            var datasourceFile = MirrorPath(root, "datasources", "ds_secret.md");
            Assert.True(File.Exists(datasourceFile));
            var datasourceText = File.ReadAllText(datasourceFile);
            Assert.Contains("# 数据源：机密库", datasourceText);
            Assert.Contains("payments", datasourceText);
            Assert.DoesNotContain("supersecret", datasourceText);
            Assert.DoesNotContain("Password", datasourceText);
            Assert.DoesNotContain("Server=", datasourceText);
            Assert.DoesNotContain("local.db", datasourceText);
            Assert.True(File.Exists(Path.Combine(root, "knowledge", "notes", "user-note.md")));

            // Syncing from stored definitions also creates datasource mirrors written outside ArtifactApplier.
            Assert.True(File.Exists(MirrorPath(root, "datasources", "ds_orders.md")));
            Assert.True(File.Exists(tableFile));

            // Mirrors are retrievable by keyword and by semantic search (no literal overlap).
            var keyword = await workspace.Knowledge.SearchAsync("销售总额", 5, "keyword");
            Assert.Contains(keyword.Hits, hit => hit.Path == "notes/definitions/metrics/m_total.md");
            var semantic = await workspace.Knowledge.SearchAsync("收入怎么计算", 5, "semantic");
            Assert.True(semantic.EmbeddingUsed);
            Assert.Contains(semantic.Hits, hit => hit.Path == "notes/definitions/metrics/m_total.md");
            var tableHit = await workspace.Knowledge.SearchAsync("区域销售表", 5, "keyword");
            Assert.Contains(tableHit.Hits, hit => hit.Path == "notes/definitions/tables/t_region.md");

            // Removing definitions removes their mirror files and index rows on the next sync.
            Assert.True(workspace.Store.DeleteMetric("m_double"));
            Assert.True(workspace.Store.DeleteDataSource("ds_secret"));
            Assert.True(await workspace.Knowledge.SyncAsync());
            Assert.False(File.Exists(derivedFile));
            Assert.False(File.Exists(datasourceFile));
            Assert.True(File.Exists(metricFile));
            var documents = workspace.Knowledge.ListDocuments();
            Assert.DoesNotContain(documents, doc => doc.Path.Contains("m_double"));
            Assert.DoesNotContain(documents, doc => doc.Path.Contains("ds_secret"));
            Assert.Contains(documents, doc => doc.Path == "notes/definitions/metrics/m_total.md");
            Assert.Contains(documents, doc => doc.Path == "notes/user-note.md");
            var afterDelete = await workspace.Knowledge.SearchAsync("翻倍金额", 5, "keyword");
            Assert.DoesNotContain(afterDelete.Hits, hit => hit.Path == "notes/definitions/metrics/m_double.md");
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public async Task Definition_saved_during_a_run_is_searchable_in_the_same_run()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            BiAgentTestKit.CreateSalesDatabase(root);
            var client = new ScriptedChatClient(new[]
            {
                BiAgentTestKit.ToolCall("submit_report_plan", Json(new
                {
                    title = "2026年1月销售分析报告",
                    period = "2026-01-01 至 2026-01-31（数据中最新完整月）",
                    scope = "分析 2026 年 1 月各区域销售表现。",
                    dataSources = new[] { "orders — 订单明细" },
                    metrics = new[] { new { name = "总金额", definition = "SUM(amount)" } },
                    sections = new[] { new { title = "概览", content = "KPI 卡片" } },
                    assumptions = new[] { "金额单位为元" },
                    outputs = new[] { "html" }
                })),
                BiAgentTestKit.ToolCall("add_datasource",
                    Json(new { connection = "sales", table = "orders", id = "ds_orders", name = "订单明细" })),
                BiAgentTestKit.ToolCall("draft_definition", MetricJson("m_total", "总金额")),
                BiAgentTestKit.ToolCall("kb_search", Json(new { query = "订单明细" })),
                BiAgentTestKit.Final("已完成。")
            });
            var config = new BiConfig
            {
                Model = "fake-model",
                BaseUrl = "http://127.0.0.1:9/v1",
                ApiKey = "test-key",
                Autonomy = BiAutonomy.Auto,
                Formats = new List<string> { "html" },
                MaxSteps = 30,
                MaxToolResultChars = 20_000,
                TimeoutSeconds = 30
            };
            var host = new BiAgentHost(root, chatFactory: _ => client, configOverride: config);
            host.SaveConnection(new BiConnectionInput
            {
                Id = "sales", Name = "销售库", Type = "sqlite", FilePath = Path.Combine(root, "samples", "sales.db")
            });

            var record = await host.RunAndWaitAsync(new BiRunStartRequest { Prompt = "出个 2026年1月销售分析报告" }, null);

            Assert.Equal(BiRunStatus.Succeeded, record.Status);
            Assert.Null(record.Error);
            var kbStep = Assert.Single(record.Steps, step => step.Name == "kb_search");
            Assert.Equal("ok", kbStep.Status);

            // The kb_search tool result in the same run already lists the freshly mirrored metric.
            var kbMessage = Assert.Single(client.Received[^1], message => message.Role == "tool" && message.Name == "kb_search");
            Assert.Contains("notes/definitions/metrics/m_total.md", kbMessage.Content);
            Assert.Contains("notes/definitions/datasources/ds_orders.md", kbMessage.Content);
            Assert.True(File.Exists(MirrorPath(root, "metrics", "m_total.md")));
            Assert.True(File.Exists(MirrorPath(root, "datasources", "ds_orders.md")));
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }
}
