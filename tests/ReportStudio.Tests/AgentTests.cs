using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Agent;
using ReportStudio.Dashboards;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Security;
using ReportStudio.Tables;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

public class AgentTests
{
    // ---------------------------------------------------------------- test doubles

    private sealed class ScriptedClient : IChatCompletionClient
    {
        private readonly Queue<AgentCompletion> _responses;

        public ScriptedClient(params AgentCompletion[] responses) => _responses = new Queue<AgentCompletion>(responses);

        public string Model => "scripted-model";
        public List<List<AgentChatMessage>> Calls { get; } = new();
        public List<List<AgentToolSpec>> ToolLists { get; } = new();
        public List<string?> SessionIds { get; } = new();

        public Task<AgentCompletion> CompleteAsync(IReadOnlyList<AgentChatMessage> messages,
            IReadOnlyList<AgentToolSpec> tools, CancellationToken cancellationToken = default, string? sessionId = null)
        {
            SessionIds.Add(sessionId);
            Calls.Add(messages.Select(message => new AgentChatMessage
            {
                Role = message.Role,
                Content = message.Content,
                ToolCalls = message.ToolCalls?.ToList(),
                ToolCallId = message.ToolCallId,
                Name = message.Name,
                ImageDataUrls = message.ImageDataUrls?.ToList()
            }).ToList());
            ToolLists.Add(tools.ToList());
            return Task.FromResult(_responses.Dequeue());
        }
    }

    private sealed class StubHandler(string response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string RequestBody { get; private set; } = "";
        public string? Authorization { get; private set; }
        public Uri? Uri { get; private set; }
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            Authorization = request.Headers.Authorization?.ToString();
            Uri = request.RequestUri;
            foreach (var header in request.Headers) Headers[header.Key] = string.Join(", ", header.Value);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }
    }

    private static (AgentToolCatalog Catalog, XlsxService Xlsx, MetricEngine Metrics, TableEngine Tables) Catalog(
        TestEnv env, string? role = null, AgentOptions? options = null)
    {
        var security = new RowSecurityContext { Role = role };
        var xlsx = new XlsxService(env.Files, env.Store, security);
        var metrics = new MetricEngine(env.Store, xlsx);
        var tables = new TableEngine(env.Store, xlsx);
        return (new AgentToolCatalog(env.Store, xlsx, metrics, tables, options), xlsx, metrics, tables);
    }

    /// <summary>Catalog wired with a scripted vision client and the tenant upload store.</summary>
    private static (AgentToolCatalog Catalog, AgentUploadStore Uploads) ImageCatalog(
        TestEnv env, IChatCompletionClient visionClient, bool configured = true)
    {
        var security = new RowSecurityContext();
        var xlsx = new XlsxService(env.Files, env.Store, security);
        var metrics = new MetricEngine(env.Store, xlsx);
        var tables = new TableEngine(env.Store, xlsx);
        var uploads = new AgentUploadStore(env.Paths.TempDir);
        var catalog = new AgentToolCatalog(env.Store, xlsx, metrics, tables, null,
            new AgentVisionClient(visionClient, "vision-model", configured), uploads);
        return (catalog, uploads);
    }

    private static async Task<AgentToolResult> RunTool(AgentToolCatalog catalog, string name, string json)
    {
        using var document = JsonDocument.Parse(json);
        var tool = catalog.Find(name) ?? throw new InvalidOperationException($"missing tool {name}");
        return await tool.Execute(document.RootElement, CancellationToken.None);
    }

    // ---------------------------------------------------------------- catalog / loop

    [Fact]
    public void Agent_tools_expose_valid_json_schemas()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;

        Assert.Equal(22, catalog.Tools.Count);
        Assert.Contains(catalog.Tools, tool => tool.Name == "arrange_dashboard");
        Assert.Contains(catalog.Tools, tool => tool.Name == "style_dashboard");
        Assert.Contains(catalog.Tools, tool => tool.Name == "create_dashboard_from_image");
        Assert.Contains(catalog.Tools, tool => tool.Name == "inspect_template");
        Assert.Contains(catalog.Tools, tool => tool.Name == "review_report");
        Assert.Contains(catalog.Tools, tool => tool.Name == "analyze_metric_changes");
        Assert.Contains(catalog.Tools, tool => tool.Name == "triage_alerts");
        Assert.Contains(catalog.Tools, tool => tool.Name == "scan_sensitive_fields");
        Assert.Contains(catalog.Tools, tool => tool.Name == "draft_report_package");
        Assert.Contains(catalog.Tools, tool => tool.Name == "migrate_legacy_report");
        Assert.Contains(catalog.Tools, tool => tool.Name == "migrate_report_from_image");
        Assert.Equal(catalog.Tools.Count, catalog.Specs.Count);
        Assert.Equal(catalog.Tools.Count, catalog.Tools.Select(tool => tool.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var tool in catalog.Tools)
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.Title));
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));
            using var schema = JsonDocument.Parse(tool.ToSpec().ParametersJson);
            Assert.Equal(JsonValueKind.Object, schema.RootElement.ValueKind);
            Assert.Equal("object", schema.RootElement.GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task Agent_loop_executes_a_tool_and_returns_the_deterministic_value()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        var client = new ScriptedClient(
            new AgentCompletion
            {
                ToolCalls =
                {
                    new AgentToolCall
                    {
                        Id = "call_1",
                        Name = "run_query",
                        Arguments = """{"sourceIds":["ds_test"],"sql":"SELECT COUNT(*) AS n FROM \"ds_test\""}"""
                    }
                }
            },
            new AgentCompletion { Content = "共有 3 条记录。" });
        var runner = new AgentRunner(client, catalog, new AgentOptions { Model = "scripted-model", MaxSteps = 4 });

        var result = await runner.RunAsync("测试明细里有多少条记录？");

        Assert.Equal("共有 3 条记录。", result.Reply);
        Assert.Equal("scripted-model", result.Model);
        Assert.False(result.Truncated);
        var step = Assert.Single(result.Steps);
        Assert.Equal("run_query", step.Name);
        Assert.Equal("ok", step.Status);
        Assert.NotNull(step.Result);
        Assert.Equal(3, step.Result!["rows"]![0]![0]!.GetValue<int>());
        var artifact = Assert.Single(result.Artifacts);
        Assert.Equal("dataResult", artifact.Kind);
        Assert.NotNull(artifact.Data!["rows"]);

        // The second model call must contain the tool result as a "tool" message.
        Assert.Equal(2, client.Calls.Count);
        var toolMessage = Assert.Single(client.Calls[1], message => message.Role == "tool");
        Assert.Equal("call_1", toolMessage.ToolCallId);
        Assert.Contains("\"rows\":[[3]]", toolMessage.Content);
        // The first call sends the system prompt + user message and the tool definitions.
        Assert.Equal("system", client.Calls[0][0].Role);
        Assert.Equal("user", client.Calls[0][^1].Role);
        Assert.Equal(catalog.Tools.Count, client.ToolLists[0].Count);
        // The final answer call still has tools available (the agent loop, not a forced final call).
        Assert.Equal(catalog.Tools.Count, client.ToolLists[1].Count);
    }

    [Fact]
    public async Task Agent_runner_reports_unknown_tools_to_the_model_and_finishes()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        var client = new ScriptedClient(
            new AgentCompletion { ToolCalls = { new AgentToolCall { Id = "call_x", Name = "does_not_exist", Arguments = "{}" } } },
            new AgentCompletion { Content = "抱歉，工具不可用。" });
        var runner = new AgentRunner(client, catalog, new AgentOptions { Model = "scripted-model", MaxSteps = 3 });

        var result = await runner.RunAsync("hi");

        Assert.Equal("抱歉，工具不可用。", result.Reply);
        Assert.Equal("error", Assert.Single(result.Steps).Status);
        Assert.Contains("未知工具", client.Calls[1].Last(message => message.Role == "tool").Content);
    }

    [Fact]
    public async Task Agent_runner_returns_a_final_answer_when_tools_are_still_requested_at_max_steps()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        var toolCall = new AgentCompletion
        {
            ToolCalls = { new AgentToolCall { Id = "call_1", Name = "list_definitions", Arguments = "{\"kind\":\"metric\"}" } }
        };
        var client = new ScriptedClient(toolCall, new AgentCompletion { Content = "最后一次总结。" });
        var runner = new AgentRunner(client, catalog, new AgentOptions { Model = "scripted-model", MaxSteps = 1 });

        var result = await runner.RunAsync("列出度量值");

        Assert.True(result.Truncated);
        Assert.Equal("最后一次总结。", result.Reply);
        Assert.Empty(client.ToolLists[1]); // final call is made without tools
    }

    // ---------------------------------------------------------------- deterministic engine + RLS

    [Fact]
    public async Task Engine_tools_return_values_from_the_metric_engine()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        var result = await RunTool(catalog, "evaluate_metric", """{"id":"m_qty"}""");

        var node = JsonNode.Parse(result.Content)!;
        Assert.Equal(6d, node["value"]!.GetValue<double>());
        Assert.Contains("数量合计", result.Content);
    }

    [Fact]
    public async Task Adhoc_query_is_filtered_by_the_callers_row_security()
    {
        using var env = new TestEnv();
        var source = env.Store.DataSources.First(item => item.Id == TestEnv.SourceId);
        source.RowSecurity.Add(new RowSecurityRule
        {
            Name = "只看乙", Clause = "\"类别\" = '乙'", Roles = new List<string> { "Analyst" }
        });

        var analyst = Catalog(env, "Analyst").Catalog;
        var allowed = await RunTool(analyst, "run_query",
            """{"sourceIds":["ds_test"],"sql":"SELECT COUNT(*) AS n FROM \"ds_test\""}""");
        var allowedNode = JsonNode.Parse(allowed.Content)!;
        Assert.Equal("1", allowedNode["rows"]![0]![0]!.ToString());

        var outsider = Catalog(env, "Other").Catalog;
        var denied = await RunTool(outsider, "run_query",
            """{"sourceIds":["ds_test"],"sql":"SELECT COUNT(*) AS n FROM \"ds_test\""}""");
        var deniedNode = JsonNode.Parse(denied.Content)!;
        Assert.Equal("0", deniedNode["rows"]![0]![0]!.ToString());
    }

    [Fact]
    public async Task Run_query_rejects_statements_that_are_not_read_only_selects()
    {
        using var env = new TestEnv();
        var tool = Catalog(env).Catalog.Find("run_query")!;
        using var args = JsonDocument.Parse("""{"sourceIds":["ds_test"],"sql":"DELETE FROM \"ds_test\""}""");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => tool.Execute(args.RootElement, CancellationToken.None));
        Assert.Contains("SELECT", error.Message);
    }

    [Fact]
    public async Task Query_results_are_capped_and_marked_truncated()
    {
        using var env = new TestEnv();
        var result = await RunTool(Catalog(env).Catalog, "run_query",
            """{"sourceIds":["ds_test"],"sql":"SELECT * FROM \"ds_test\" ORDER BY \"名称\"","limit":2}""");
        var node = JsonNode.Parse(result.Content)!;
        Assert.Equal(2, node["returnedRows"]!.GetValue<int>());
        Assert.True(node["truncated"]!.GetValue<bool>());
        Assert.Equal(2, node["rows"]!.AsArray().Count);
    }

    [Fact]
    public async Task Run_query_supports_cte_and_grouped_queries()
    {
        using var env = new TestEnv();
        var result = await RunTool(Catalog(env).Catalog, "run_query",
            """{"sourceIds":["ds_test"],"sql":"WITH x AS (SELECT \"类别\" AS cat FROM \"ds_test\") SELECT cat, COUNT(*) AS n FROM x GROUP BY cat ORDER BY cat"}""");
        var node = JsonNode.Parse(result.Content)!;
        var rows = node["rows"]!.AsArray();
        Assert.Equal(2, rows.Count);
        var counts = rows.ToDictionary(row => row![0]!.GetValue<string>(), row => row![1]!.ToString());
        Assert.Equal("2", counts["甲"]);
        Assert.Equal("1", counts["乙"]);
    }

    [Fact]
    public async Task Run_query_outputs_sql_by_default_and_can_hide_it_by_configuration()
    {
        using var env = new TestEnv();
        const string sql = "SELECT \"类别\", COUNT(*) AS n FROM \"ds_test\" GROUP BY \"类别\" ORDER BY \"类别\"";

        var shown = await RunTool(Catalog(env).Catalog, "run_query",
            $$"""{"sourceIds":["ds_test"],"sql":{{JsonSerializer.Serialize(sql)}}}""");
        var shownNode = JsonNode.Parse(shown.Content)!;
        Assert.Equal(sql, shownNode["sql"]!.GetValue<string>());
        Assert.Equal(sql, shown.Artifact!.Data!["sql"]!.GetValue<string>());

        var hidden = await RunTool(Catalog(env, options: new AgentOptions { OutputSql = false }).Catalog, "run_query",
            $$"""{"sourceIds":["ds_test"],"sql":{{JsonSerializer.Serialize(sql)}}}""");
        var hiddenNode = JsonNode.Parse(hidden.Content)!;
        Assert.Null(hiddenNode["sql"]);
        Assert.Null(hidden.Artifact!.Data!["sql"]);
        Assert.DoesNotContain("SELECT", hidden.Content);
        Assert.Equal(2, hiddenNode["returnedRows"]!.GetValue<int>());
        Assert.Equal(2, hidden.Artifact!.Data!["rows"]!.AsArray().Count);
    }

    [Fact]
    public async Task Runner_hides_sql_in_steps_artifacts_and_prompt_when_output_is_disabled()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env, options: new AgentOptions { OutputSql = false }).Catalog;
        const string sql = "SELECT COUNT(*) AS n FROM \"ds_test\"";
        var client = new ScriptedClient(
            new AgentCompletion
            {
                ToolCalls =
                {
                    new AgentToolCall
                    {
                        Id = "call_1", Name = "run_query",
                        Arguments = $$"""{"sourceIds":["ds_test"],"sql":{{JsonSerializer.Serialize(sql)}}}"""
                    }
                }
            },
            new AgentCompletion { Content = "共有 3 条记录。" });
        var options = new AgentOptions { Model = "scripted-model", MaxSteps = 3, OutputSql = false };
        var runner = new AgentRunner(client, catalog, options);

        var result = await runner.RunAsync("统计记录数");

        Assert.Contains("Raw SQL output is disabled", client.Calls[0][0].Content);
        var step = Assert.Single(result.Steps);
        Assert.Equal("run_query", step.Name);
        Assert.Null(step.Arguments!["sql"]);
        Assert.Null(step.Result!["sql"]);
        var artifact = Assert.IsType<AgentArtifact>(Assert.Single(result.Artifacts));
        Assert.Equal("dataResult", artifact.Kind);
        Assert.Null(artifact.Data!["sql"]);
        Assert.Single(artifact.Data!["rows"]!.AsArray());
        Assert.DoesNotContain(sql, step.Arguments!.ToJsonString());
        Assert.DoesNotContain(sql, step.Result!.ToJsonString());
    }

    [Fact]
    public void Export_helper_builds_xlsx_and_csv_from_a_query_result_card()
    {
        using var env = new TestEnv();
        using var document = JsonDocument.Parse("""
        {
          "columns": [
            {"name": "类别", "type": "VARCHAR"},
            {"name": "数量", "type": "BIGINT"}
          ],
          "rows": [["甲", 2], ["乙", 1.5], ["丙", null]]
        }
        """);

        Assert.True(AgentDataExport.TryBuildTable(document.RootElement, "查询结果", out var table, out var error));
        Assert.Null(error);
        Assert.Equal(2, table.Columns.Count);
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal("Number", table.Columns[1].Type);

        var csv = System.Text.Encoding.UTF8.GetString(TableExporter.ToCsv(table));
        Assert.Contains("类别,数量", csv);
        Assert.Contains("甲,2", csv);
        Assert.Contains("乙,1.5", csv);

        var xlsx = TableExporter.ToXlsx(table, table.Name);
        Assert.True(xlsx.Length > 100);
        Assert.Equal((byte)'P', xlsx[0]);
        Assert.Equal((byte)'K', xlsx[1]);

        Assert.False(AgentDataExport.TryBuildTable(null, "空", out _, out var emptyError));
        Assert.NotNull(emptyError);
        using var emptyColumns = JsonDocument.Parse("""{"columns":[],"rows":[]}""");
        Assert.False(AgentDataExport.TryBuildTable(emptyColumns.RootElement, "空", out _, out var noColumnError));
        Assert.NotNull(noColumnError);
    }

    // ---------------------------------------------------------------- prompts / secrecy / drafts

    [Fact]
    public async Task Catalog_and_definition_tools_do_not_leak_credentials_or_inline_rows()
    {
        using var env = new TestEnv();
        env.Store.DataSources.Add(new DataSourceDefinition
        {
            Id = "ds_secret", Name = "秘密数据库", Type = "sqlite", ConnectionString = "super-secret-connection", Table = "t"
        });
        var inline = new DataSourceDefinition
        {
            Id = "ds_inline_agent", Name = "手填表格", Type = "inline",
            InlineColumns = { new InlineColumn { Name = "名称", Type = "Text" } },
            InlineRows = { new List<string?> { "hidden-row-value" } }
        };
        env.Store.DataSources.Add(inline);
        var catalog = Catalog(env).Catalog;

        var listed = await RunTool(catalog, "list_definitions", """{"kind":"datasource"}""");
        Assert.DoesNotContain("super-secret-connection", listed.Content);
        Assert.DoesNotContain("hidden-row-value", listed.Content);

        var connection = await RunTool(catalog, "get_definition", """{"kind":"datasource","id":"ds_secret"}""");
        Assert.DoesNotContain("super-secret-connection", connection.Content);
        Assert.Contains("hasConnectionString", connection.Content);

        var inlineResult = await RunTool(catalog, "get_definition", """{"kind":"datasource","id":"ds_inline_agent"}""");
        Assert.DoesNotContain("hidden-row-value", inlineResult.Content);
        Assert.Contains("inlineColumns", inlineResult.Content);
    }

    [Fact]
    public async Task Definition_and_template_drafts_become_reviewable_artifacts()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;

        var definition = await RunTool(catalog, "draft_definition",
            """{"kind":"metric","summary":"按站点计数","definition":{"id":"m_agent_draft","name":"站点数量","project":"默认项目","sourceId":"ds_test","agg":"count","groupBy":"类别"}}""");
        var draft = Assert.IsType<AgentArtifact>(definition.Artifact);
        Assert.Equal("definitionDraft", draft.Kind);
        Assert.Equal("metric", draft.Data!["definitionKind"]!.GetValue<string>());
        Assert.Equal("m_agent_draft", draft.Data!["definition"]!["id"]!.GetValue<string>());
        Assert.Equal("按站点计数", draft.Summary);
        // The draft must contain no persisted side effect.
        Assert.DoesNotContain(env.Store.Metrics, metric => metric.Id == "m_agent_draft");

        var html = await RunTool(catalog, "create_template_draft",
            """{"title":"月度报告","format":"html","content":"<html><body><p>{{metric.m_total}}</p></body></html>"}""");
        var htmlDraft = html.Artifact!;
        Assert.Equal("templateDraft", htmlDraft.Kind);
        Assert.Equal("html", htmlDraft.Data!["format"]!.GetValue<string>());
        Assert.Contains("{{metric.m_total}}", htmlDraft.Data!["content"]!.GetValue<string>());
        Assert.False(htmlDraft.Data!["bytes"]!.GetValue<int>() == 0);

        var markdown = "# 月度报告\n\n总量：{{m:m_total}}\n\n| 站点 | 数量 |\n| --- | --- |\n| 浦东 | {{m:m_total}} |\n";
        var docx = await RunTool(catalog, "create_template_draft",
            JsonSerializer.Serialize(new { title = "月度报告", format = "docx", content = markdown }));
        var docxDraft = docx.Artifact!;
        Assert.Equal("docx", docxDraft.Data!["format"]!.GetValue<string>());
        Assert.EndsWith(".docx", docxDraft.Data!["fileName"]!.GetValue<string>());
        var binary = Convert.FromBase64String(docxDraft.Data!["base64"]!.GetValue<string>());
        using (var stream = new MemoryStream(binary))
        using (var document = WordprocessingDocument.Open(stream, false))
        {
            var text = document.MainDocumentPart!.Document.Body!.InnerText;
            Assert.Contains("月度报告", text);
            Assert.Contains("{{m:m_total}}", text);
            Assert.Contains("浦东", text);
        }
        // Drafts are not saved as templates either.
        Assert.Empty(env.Store.Templates);
    }

    [Fact]
    public async Task Test_definition_returns_a_saveable_draft_card_for_complete_definitions()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;

        var metric = await RunTool(catalog, "test_definition",
            """{"kind":"metric","definition":{"id":"m_save_card","name":"保存卡片指标","project":"测试项目","sourceId":"ds_test","agg":"count"}}""");
        var metricArtifact = Assert.IsType<AgentArtifact>(metric.Artifact);
        Assert.Equal("definitionDraft", metricArtifact.Kind);
        Assert.Equal("metric", metricArtifact.Data!["definitionKind"]!.GetValue<string>());
        Assert.Equal("m_save_card", metricArtifact.Data!["definition"]!["id"]!.GetValue<string>());
        Assert.Equal("保存卡片指标", metricArtifact.Title);
        Assert.DoesNotContain(env.Store.Metrics, item => item.Id == "m_save_card");

        var table = await RunTool(catalog, "test_definition",
            """{"kind":"table","definition":{"id":"tbl_save_card","name":"保存卡片表格","project":"测试项目","sourceId":"ds_test","columns":[{"name":"名称","kind":"field","field":"名称"}]}}""");
        var tableArtifact = Assert.IsType<AgentArtifact>(table.Artifact);
        Assert.Equal("definitionDraft", tableArtifact.Kind);
        Assert.Equal("table", tableArtifact.Data!["definitionKind"]!.GetValue<string>());
        Assert.Equal("tbl_save_card", tableArtifact.Data!["definition"]!["id"]!.GetValue<string>());
        Assert.DoesNotContain(env.Store.Tables, item => item.Id == "tbl_save_card");

        // An incomplete definition (no id/name) cannot be saved, so no card is offered.
        var incomplete = await RunTool(catalog, "test_definition",
            """{"kind":"metric","definition":{"sourceId":"ds_test","agg":"count"}}""");
        Assert.Null(incomplete.Artifact);
    }

    [Fact]
    public async Task Test_definition_dashboard_validates_and_returns_a_saveable_draft_card()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        const string dashboardJson = """
            {"id":"dash_agent_test","name":"测试看板","project":"测试项目","width":1200,"height":700,
             "canvases":[{"id":"cv_1","name":"画布 1","isStart":true,"cards":[
               {"id":"c1","type":"chart","title":"数量瀑布","x":20,"y":20,"w":400,"h":240,
                "chartType":"waterfall","metricIds":["m_count","m_qty"]},
               {"id":"c2","type":"metric","title":"记录数","x":440,"y":20,"w":200,"h":120,"metricId":"m_count"}
             ]}]}
            """;

        var result = await RunTool(catalog, "test_definition",
            $$"""{"kind":"dashboard","definition":{{dashboardJson}}}""");
        var artifact = Assert.IsType<AgentArtifact>(result.Artifact);
        Assert.Equal("definitionDraft", artifact.Kind);
        Assert.Equal("dashboard", artifact.Data!["definitionKind"]!.GetValue<string>());
        Assert.Equal("dash_agent_test", artifact.Data!["definition"]!["id"]!.GetValue<string>());
        Assert.Equal("测试看板", artifact.Title);
        Assert.Contains("看板校验通过：1 个画布 / 2 张卡片", result.Summary);
        Assert.Contains("\"cardCount\":2", result.Content);
        Assert.DoesNotContain(env.Store.Dashboards, item => item.Id == "dash_agent_test");

        // The same card also comes from draft_definition, which is what the prompt asks the model to call.
        var draft = await RunTool(catalog, "draft_definition",
            $$"""{"kind":"dashboard","summary":"含瀑布图卡片","definition":{{dashboardJson}}}""");
        var draftArtifact = Assert.IsType<AgentArtifact>(draft.Artifact);
        Assert.Equal("definitionDraft", draftArtifact.Kind);
        Assert.Equal("dashboard", draftArtifact.Data!["definitionKind"]!.GetValue<string>());

        // Structural mistakes surface as tool errors so the model can fix them before the user saves.
        var badChart = await Assert.ThrowsAsync<InvalidOperationException>(() => RunTool(catalog, "test_definition",
            """{"kind":"dashboard","definition":{"id":"dash_bad","name":"坏看板","canvases":[{"id":"cv","name":"画布","cards":[{"id":"c1","type":"chart","title":"图","chartType":"radar","metricId":"m_count"}]}]}}"""));
        Assert.Contains("chartType", badChart.Message);
        var noBinding = await Assert.ThrowsAsync<InvalidOperationException>(() => RunTool(catalog, "test_definition",
            """{"kind":"dashboard","definition":{"id":"dash_bad2","name":"坏看板","canvases":[{"id":"cv","name":"画布","cards":[{"id":"c1","type":"chart","title":"图","chartType":"bar"}]}]}}"""));
        Assert.Contains("数据绑定", noBinding.Message);
        var noCards = await Assert.ThrowsAsync<InvalidOperationException>(() => RunTool(catalog, "test_definition",
            """{"kind":"dashboard","definition":{"id":"dash_bad3","name":"空看板","canvases":[{"id":"cv","name":"画布","cards":[]}]}}"""));
        Assert.Contains("至少需要一张卡片", noCards.Message);
    }

    private static DashboardDefinition ArrangeSampleDashboard() => new()
    {
        Id = "dash_layout",
        Name = "排版测试",
        Project = "测试项目",
        Width = 1280,
        Height = 900,
        Canvases =
        {
            new DashboardCanvas
            {
                Id = "cv_main",
                Name = "主画布",
                IsStart = true,
                Cards =
                {
                    new DashboardCard { Id = "kpi", Type = "metric", Title = "记录数", MetricId = "m_count", X = 10, Y = 10, W = 300, H = 160 },
                    new DashboardCard { Id = "trend", Type = "chart", Title = "趋势", ChartType = "line", MetricId = "m_by_cat", X = 10, Y = 200, W = 560, H = 340 },
                    new DashboardCard { Id = "rank", Type = "chart", Title = "排行", ChartType = "bar", MetricId = "m_by_cat", X = 600, Y = 200, W = 560, H = 340 },
                    new DashboardCard { Id = "detail", Type = "table", Title = "明细", TableId = "tbl_dash", X = 20, Y = 600, W = 600, H = 360 }
                }
            }
        }
    };

    [Fact]
    public async Task Arrange_dashboard_tool_returns_a_saveable_draft_with_engine_geometry()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        env.Store.Save(ArrangeSampleDashboard());

        var result = await RunTool(catalog, "arrange_dashboard", """
            {"id":"dash_layout","canvasId":"cv_main","plan":{"rows":[
              {"height":120,"cards":[{"cardId":"kpi","span":12}]},
              {"cards":[{"cardId":"trend","span":8},{"cardId":"rank","span":4}]}
            ]},"summary":"KPI 一行，趋势与排行 2:1"}
            """);

        var artifact = Assert.IsType<AgentArtifact>(result.Artifact);
        Assert.Equal("definitionDraft", artifact.Kind);
        Assert.Equal("dashboard", artifact.Data!["definitionKind"]!.GetValue<string>());
        Assert.Equal("KPI 一行，趋势与排行 2:1", artifact.Summary);
        var definition = artifact.Data!["definition"]!;
        Assert.Equal("dash_layout", definition["id"]!.GetValue<string>());
        var cards = definition["canvases"]![0]!["cards"]!.AsArray();
        JsonNode Card(string id) => cards.Single(node => node!["id"]!.GetValue<string>() == id)!;

        var kpi = Card("kpi");
        Assert.Equal(24, kpi["x"]!.GetValue<double>());
        Assert.Equal(24, kpi["y"]!.GetValue<double>());
        Assert.Equal(120, kpi["h"]!.GetValue<double>());
        Assert.Equal(1280 - 48, kpi["w"]!.GetValue<double>(), 3);

        var trend = Card("trend");
        var rank = Card("rank");
        Assert.Equal(trend["y"]!.GetValue<double>(), rank["y"]!.GetValue<double>());
        Assert.True(trend["x"]!.GetValue<double>() < rank["x"]!.GetValue<double>());
        var ratio = trend["w"]!.GetValue<double>() / rank["w"]!.GetValue<double>();
        Assert.InRange(ratio, 1.98, 2.02);

        // Unplanned cards are appended in an automatic row instead of being dropped.
        var detail = Card("detail");
        Assert.True(detail["y"]!.GetValue<double>() > trend["y"]!.GetValue<double>() + trend["h"]!.GetValue<double>());
        Assert.Equal(1280 - 48, detail["w"]!.GetValue<double>(), 3);

        Assert.Contains("\"arranged\"", result.Content);
        Assert.Contains("看板「排版测试」已排版", result.Summary);

        // The stored dashboard is untouched and the draft is not saved.
        var stored = env.Store.Dashboards.Single(item => item.Id == "dash_layout");
        Assert.Equal(10, stored.Canvases[0].Cards.Single(card => card.Id == "kpi").X);
    }

    [Fact]
    public async Task Arrange_dashboard_tool_accepts_an_unsaved_definition_and_reports_bad_card_ids()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        const string definitionJson = """
            {"id":"dash_new","name":"新看板","project":"测试项目","width":1200,"height":700,
             "canvases":[{"id":"cv","name":"画布","isStart":true,"cards":[
               {"id":"k1","type":"metric","title":"指标一","metricId":"m_count","x":500,"y":500,"w":300,"h":150},
               {"id":"k2","type":"metric","title":"指标二","metricId":"m_count","x":10,"y":10,"w":300,"h":150}
             ]}]}
            """;

        var result = await RunTool(catalog, "arrange_dashboard",
            $$"""{"definition":{{definitionJson}}}""");
        var artifact = Assert.IsType<AgentArtifact>(result.Artifact);
        var cards = artifact.Data!["definition"]!["canvases"]![0]!["cards"]!.AsArray();
        var k1 = cards.Single(node => node!["id"]!.GetValue<string>() == "k1")!;
        var k2 = cards.Single(node => node!["id"]!.GetValue<string>() == "k2")!;
        Assert.Equal(k1["y"]!.GetValue<double>(), k2["y"]!.GetValue<double>());
        Assert.True(k2["x"]!.GetValue<double>() < k1["x"]!.GetValue<double>());
        Assert.DoesNotContain(env.Store.Dashboards, item => item.Id == "dash_new");

        env.Store.Save(ArrangeSampleDashboard());
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => RunTool(catalog, "arrange_dashboard",
            """{"id":"dash_layout","plan":{"rows":[{"cards":[{"cardId":"typo","span":6}]}]}}"""));
        Assert.Contains("不存在的卡片", unknown.Message);
        Assert.Contains("trend", unknown.Message);

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => RunTool(catalog, "arrange_dashboard",
            """{"id":"dash_nope"}"""));
        Assert.Contains("看板不存在", missing.Message);
    }

    [Fact]
    public async Task Runner_replaces_an_earlier_dashboard_draft_when_the_same_dashboard_is_arranged()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        const string rawDefinition = """
            {"id":"dash_same","name":"同看板","project":"测试项目","width":1200,"height":700,
             "canvases":[{"id":"cv","name":"画布","isStart":true,"cards":[
               {"id":"k1","type":"metric","title":"指标一","metricId":"m_count","x":500,"y":500,"w":300,"h":150},
               {"id":"k2","type":"metric","title":"指标二","metricId":"m_count","x":10,"y":10,"w":300,"h":150}
             ]}]}
            """;
        var client = new ScriptedClient(
            new AgentCompletion
            {
                ToolCalls =
                {
                    new AgentToolCall
                    {
                        Id = "call_draft", Name = "draft_definition",
                        Arguments = $$"""{"kind":"dashboard","definition":{{rawDefinition}}}"""
                    }
                }
            },
            new AgentCompletion
            {
                ToolCalls =
                {
                    new AgentToolCall
                    {
                        Id = "call_arrange", Name = "arrange_dashboard",
                        Arguments = $$"""{"definition":{{rawDefinition}}}"""
                    }
                }
            },
            new AgentCompletion { Content = "已按网格重新排版。" });

        var runner = new AgentRunner(client, catalog, new AgentOptions { Model = "scripted-model", MaxSteps = 4 });
        var result = await runner.RunAsync("把这个看板重新排版");

        var artifact = Assert.Single(result.Artifacts);
        Assert.Equal("dashboard", artifact.Data!["definitionKind"]!.GetValue<string>());
        var cards = artifact.Data!["definition"]!["canvases"]![0]!["cards"]!.AsArray();
        // The surviving card is the arranged proposal: k1 and k2 now share the first row.
        var k1 = cards.Single(node => node!["id"]!.GetValue<string>() == "k1")!;
        var k2 = cards.Single(node => node!["id"]!.GetValue<string>() == "k2")!;
        Assert.Equal(24, k1["y"]!.GetValue<double>());
        Assert.Equal(24, k2["y"]!.GetValue<double>());
    }

    [Fact]
    public void Prompt_guides_ai_layout_through_arrange_dashboard()
    {
        var prompt = AgentPrompt.Build();
        Assert.Contains("arrange_dashboard", prompt);
        Assert.Contains("NEVER hand-write x/y/w/h", prompt);
        Assert.Contains("style_dashboard", prompt);
        Assert.Contains("create_dashboard_from_image", prompt);
        Assert.Contains("Available tool names: ", prompt);
    }

    [Fact]
    public async Task Style_dashboard_applies_a_preset_and_returns_a_saveable_draft_without_touching_the_store()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        env.Store.Save(ArrangeSampleDashboard());

        var result = await RunTool(catalog, "style_dashboard",
            """{"id":"dash_layout","preset":"cockpit","summary":"深色大屏风格"}""");

        var artifact = Assert.IsType<AgentArtifact>(result.Artifact);
        Assert.Equal("definitionDraft", artifact.Kind);
        Assert.Equal("dashboard", artifact.Data!["definitionKind"]!.GetValue<string>());
        Assert.Equal("深色大屏风格", artifact.Summary);
        var definition = artifact.Data!["definition"]!;
        var theme = definition["theme"]!;
        Assert.Equal("#38bdf8", theme["primary"]!.GetValue<string>());
        Assert.Equal("#0f172a", theme["background"]!.GetValue<string>());
        Assert.Equal("#1e293b", theme["surface"]!.GetValue<string>());
        Assert.Equal("#e2e8f0", theme["text"]!.GetValue<string>());
        Assert.Equal(12, theme["radius"]!.GetValue<double>());
        Assert.Equal(14, theme["padding"]!.GetValue<double>());

        Assert.Equal("custom", definition["backgroundMode"]!.GetValue<string>());
        Assert.Equal("#0f172a", definition["background"]!.GetValue<string>());
        var cards = definition["canvases"]![0]!["cards"]!.AsArray();
        JsonNode Card(string id) => cards.Single(node => node!["id"]!.GetValue<string>() == id)!;

        var kpi = Card("kpi");
        Assert.Equal("custom", kpi["backgroundMode"]!.GetValue<string>());
        Assert.Equal("#1e293b", kpi["background"]!.GetValue<string>());
        Assert.Equal("#e2e8f0", kpi["color"]!.GetValue<string>());
        Assert.Equal("#334155", kpi["borderColor"]!.GetValue<string>());
        Assert.Equal(12, kpi["cornerRadius"]!.GetValue<double>());
        Assert.Equal(14, kpi["padding"]!.GetValue<double>());
        Assert.Equal("sans", kpi["fontFamily"]!.GetValue<string>());

        var trend = Card("trend");
        Assert.Equal("#38bdf8", trend["chartColor"]!.GetValue<string>());
        Assert.Equal(8, trend["seriesColors"]!.AsArray().Count);
        Assert.Equal("#38bdf8", trend["seriesColors"]![0]!.GetValue<string>());

        // The stored dashboard is untouched and the draft is not saved.
        var saved = env.Store.Dashboards.Single(item => item.Id == "dash_layout");
        Assert.Null(saved.Theme);
        Assert.Equal("#ffffff", saved.Canvases[0].Cards.Single(card => card.Id == "kpi").Background);
        Assert.Contains("\"preset\":\"cockpit\"", result.Content);
        Assert.Contains("看板「排版测试」已应用风格", result.Summary);
    }

    [Fact]
    public async Task Style_dashboard_merges_token_overrides_and_fixes_low_contrast_text()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        env.Store.Save(ArrangeSampleDashboard());

        var result = await RunTool(catalog, "style_dashboard", """
            {"id":"dash_layout","preset":"business","tokens":{"primary":"#7c3aed","radius":20,"padding":20,"chartColors":["#7c3aed","#0ea5e9"]}}
            """);
        var themed = result.Artifact!.Data!["definition"]!;
        Assert.Equal("#7c3aed", themed["theme"]!["primary"]!.GetValue<string>());
        Assert.Equal(20, themed["theme"]!["radius"]!.GetValue<double>());
        Assert.Equal(20, themed["theme"]!["padding"]!.GetValue<double>());
        // Fields not overridden keep the preset values.
        Assert.Equal("#f1f5f9", themed["theme"]!["background"]!.GetValue<string>());
        Assert.Equal("#ffffff", themed["theme"]!["surface"]!.GetValue<string>());
        Assert.Equal(2, themed["theme"]!["chartColors"]!.AsArray().Count);
        var trend = themed["canvases"]![0]!["cards"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == "trend")!;
        Assert.Equal("#7c3aed", trend["chartColor"]!.GetValue<string>());
        Assert.Equal("#7c3aed", trend["seriesColors"]![0]!.GetValue<string>());
        Assert.Equal("#0ea5e9", trend["seriesColors"]![1]!.GetValue<string>());

        // A text token unreadable on the surface is replaced by contrast ink, with a warning for the model.
        var contrast = await RunTool(catalog, "style_dashboard",
            """{"id":"dash_layout","preset":"business","tokens":{"text":"#f8fafc"}}""");
        var fixedTheme = contrast.Artifact!.Data!["definition"]!;
        Assert.Equal("#111827", fixedTheme["theme"]!["text"]!.GetValue<string>());
        Assert.Contains("对比度不足", contrast.Content);
        var kpi = fixedTheme["canvases"]![0]!["cards"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == "kpi")!;
        Assert.Equal("#111827", kpi["color"]!.GetValue<string>());

        // Tokens alone (no preset) are enough; unset tokens stay unset.
        var solo = await RunTool(catalog, "style_dashboard",
            """{"id":"dash_layout","tokens":{"primary":"#2563eb","radius":8}}""");
        var soloTheme = solo.Artifact!.Data!["definition"]!["theme"]!;
        Assert.Equal("#2563eb", soloTheme["primary"]!.GetValue<string>());
        Assert.Null(soloTheme["surface"]);
        var soloChart = solo.Artifact!.Data!["definition"]!["canvases"]![0]!["cards"]!.AsArray()
            .Single(node => node!["id"]!.GetValue<string>() == "trend")!;
        Assert.Equal("#2563eb", soloChart["chartColor"]!.GetValue<string>());
        Assert.Equal("#2563eb", soloChart["seriesColors"]![0]!.GetValue<string>());
        Assert.Equal(DashboardThemeRules.DefaultChartColors[1], soloChart["seriesColors"]![1]!.GetValue<string>());

        // An unsaved definition can be styled too, and nothing is stored.
        var inline = await RunTool(catalog, "style_dashboard", """
            {"definition":{"id":"dash_inline","name":"内联看板","project":"测试项目","width":1200,"height":700,
             "canvases":[{"id":"cv","name":"画布","isStart":true,"cards":[
               {"id":"k1","type":"metric","title":"指标","metricId":"m_count"}
             ]}]},"preset":"warm"}
            """);
        Assert.Equal("#ea580c", inline.Artifact!.Data!["definition"]!["theme"]!["primary"]!.GetValue<string>());
        Assert.DoesNotContain(env.Store.Dashboards, item => item.Id == "dash_inline");

        // Invalid input surfaces as clear tool errors.
        var empty = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunTool(catalog, "style_dashboard", """{"id":"dash_layout"}"""));
        Assert.Contains("preset 或 tokens", empty.Message);
        var unknownPreset = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunTool(catalog, "style_dashboard", """{"id":"dash_layout","preset":"neon"}"""));
        Assert.Contains("未知的风格预设", unknownPreset.Message);
        var badColours = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunTool(catalog, "style_dashboard", """{"id":"dash_layout","tokens":{"primary":"red"}}"""));
        Assert.Contains("没有有效的主题令牌", badColours.Message);
    }

    [Fact]
    public async Task OpenAi_compatible_client_sends_image_content_parts_for_vision_messages()
    {
        var handler = new StubHandler("""{"choices":[{"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}""");
        var client = new OpenAiCompatibleChatClient(new HttpClient(handler),
            new AgentOptions { BaseUrl = "http://localhost:1234/v1", Model = "vision-model" });

        var completion = await client.CompleteAsync(
            new[] { AgentChatMessage.UserWithImages("看图", new[] { "data:image/png;base64,AAAA" }) },
            Array.Empty<AgentToolSpec>());

        Assert.Equal("ok", completion.Content);
        using var document = JsonDocument.Parse(handler.RequestBody);
        var content = document.RootElement.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal(JsonValueKind.Array, content.ValueKind);
        Assert.Equal("text", content[0].GetProperty("type").GetString());
        Assert.Equal("看图", content[0].GetProperty("text").GetString());
        Assert.Equal("image_url", content[1].GetProperty("type").GetString());
        Assert.Equal("data:image/png;base64,AAAA", content[1].GetProperty("image_url").GetProperty("url").GetString());
    }

    [Fact]
    public async Task OpenAi_compatible_client_parses_token_usage_and_meai_adapter_round_trips_it()
    {
        var handler = new StubHandler("""{"choices":[{"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":12,"completion_tokens":5,"total_tokens":17}}""");
        var client = new OpenAiCompatibleChatClient(new HttpClient(handler),
            new AgentOptions { BaseUrl = "http://localhost:1234/v1", Model = "usage-model" });

        var completion = await client.CompleteAsync(new[] { AgentChatMessage.User("hi") }, Array.Empty<AgentToolSpec>());
        Assert.NotNull(completion.Usage);
        Assert.Equal(12, completion.Usage!.PromptTokens);
        Assert.Equal(5, completion.Usage.CompletionTokens);
        Assert.Equal(17, completion.Usage.TotalTokens);

        var adapter = new ReportStudio.BiAgent.CoreChatClientAdapter(client);
        var response = await adapter.GetResponseAsync(new[]
        {
            new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "hi")
        });
        Assert.Equal(12, response.Usage?.InputTokenCount);
        Assert.Equal(5, response.Usage?.OutputTokenCount);
        Assert.Equal(17, response.Usage?.TotalTokenCount);
    }

    [Fact]
    public async Task Create_dashboard_from_image_builds_a_draft_with_theme_layout_and_real_bindings()
    {
        using var env = new TestEnv();
        var visionSpec = """
            {
              "title": "电商经营看板",
              "preset": "business",
              "style": { "primary": "#7c3aed", "background": "#f8fafc", "surface": "#ffffff", "text": "#0f172a", "radius": 14, "padding": 18, "chartColors": ["#7c3aed", "#0ea5e9"] },
              "rows": [
                { "height": 120, "cards": [
                  { "role": "kpi", "title": "记录数", "span": 3, "metricId": "m_count" },
                  { "role": "metric", "title": "数量合计", "span": 3 },
                  { "role": "metric", "title": "不存在的指标", "span": 3 }
                ] },
                { "cards": [
                  { "role": "line_chart", "title": "按类别数量", "span": 8, "metricId": "m_by_cat" },
                  { "role": "chart", "title": "分类占比", "span": 4, "metricId": "m_by_cat", "chartType": "pie" }
                ] }
              ]
            }
            """;
        var vision = new ScriptedClient(new AgentCompletion { Content = "```json\n" + visionSpec + "\n```" });
        var (catalog, uploads) = ImageCatalog(env, vision);
        var saved = uploads.Save(new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 }, ".png");

        var result = await RunTool(catalog, "create_dashboard_from_image", $$"""{"uploadId":"{{saved.UploadId}}"}""");

        var artifact = Assert.IsType<AgentArtifact>(result.Artifact);
        Assert.Equal("definitionDraft", artifact.Kind);
        Assert.Equal("dashboard", artifact.Data!["definitionKind"]!.GetValue<string>());
        var definition = artifact.Data!["definition"]!;
        Assert.Equal("电商经营看板", definition["name"]!.GetValue<string>());
        Assert.StartsWith("dash_", definition["id"]!.GetValue<string>());
        Assert.Equal(1280, definition["width"]!.GetValue<double>());
        Assert.InRange(definition["height"]!.GetValue<double>(), 600, 2400);
        Assert.Equal("#7c3aed", definition["theme"]!["primary"]!.GetValue<string>());
        Assert.Equal(14, definition["theme"]!["radius"]!.GetValue<double>());
        Assert.Equal(18, definition["theme"]!["padding"]!.GetValue<double>());
        Assert.Equal("custom", definition["backgroundMode"]!.GetValue<string>());
        Assert.Equal("#f8fafc", definition["background"]!.GetValue<string>());

        var cards = definition["canvases"]![0]!["cards"]!.AsArray();
        Assert.Equal(5, cards.Count);
        JsonNode Card(string title) => cards.Single(node => node!["title"]!.GetValue<string>() == title)!;

        // Row 1: three KPI-width blocks share one band; the engine keeps the explicit row height.
        var kpi = Card("记录数");
        var qty = Card("数量合计");
        var missing = Card("不存在的指标");
        Assert.Equal("metric", kpi["type"]!.GetValue<string>());
        Assert.Equal("m_count", kpi["metricId"]!.GetValue<string>());
        Assert.Equal("m_qty", qty["metricId"]!.GetValue<string>());   // matched by title against the workspace metric name
        Assert.Equal(kpi["y"]!.GetValue<double>(), qty["y"]!.GetValue<double>());
        Assert.Equal(kpi["y"]!.GetValue<double>(), missing["y"]!.GetValue<double>());
        Assert.Equal(120, kpi["h"]!.GetValue<double>());
        Assert.True(kpi["x"]!.GetValue<double>() < qty["x"]!.GetValue<double>());
        // Theme tokens were applied to the cards.
        Assert.Equal("#ffffff", kpi["background"]!.GetValue<string>());
        Assert.Equal("#0f172a", kpi["color"]!.GetValue<string>());
        Assert.Equal(14, kpi["cornerRadius"]!.GetValue<double>());
        Assert.Equal(18, kpi["padding"]!.GetValue<double>());
        Assert.Equal("sans", kpi["fontFamily"]!.GetValue<string>());

        // Unmatched region degrades to a text card instead of inventing data.
        Assert.Equal("text", missing["type"]!.GetValue<string>());
        Assert.Null(missing["metricId"]);
        Assert.Contains("未匹配到工作区数据", missing["text"]!.GetValue<string>());
        Assert.Contains("\"unmapped\":[\"不存在的指标\"]", result.Content);

        // Row 2: the 8:4 split follows the spec order and the chart palette override.
        var trend = Card("按类别数量");
        var share = Card("分类占比");
        Assert.Equal("chart", trend["type"]!.GetValue<string>());
        Assert.Equal("line", trend["chartType"]!.GetValue<string>());
        Assert.Equal("m_by_cat", trend["metricId"]!.GetValue<string>());
        Assert.Equal(trend["y"]!.GetValue<double>(), share["y"]!.GetValue<double>());
        Assert.Equal("pie", share["chartType"]!.GetValue<string>());
        Assert.InRange(trend["w"]!.GetValue<double>() / share["w"]!.GetValue<double>(), 1.98, 2.02);
        Assert.True(trend["y"]!.GetValue<double>() > kpi["y"]!.GetValue<double>() + kpi["h"]!.GetValue<double>());
        Assert.Equal("#7c3aed", trend["chartColor"]!.GetValue<string>());
        Assert.Equal("#7c3aed", trend["seriesColors"]![0]!.GetValue<string>());
        Assert.Equal("#0ea5e9", trend["seriesColors"]![1]!.GetValue<string>());
        Assert.Contains("未匹配到数据", artifact.Summary!);

        // The vision model got one message carrying the image data URL and the workspace catalog.
        var call = Assert.Single(vision.Calls);
        var visionMessage = Assert.Single(call);
        Assert.Single(visionMessage.ImageDataUrls!);
        Assert.StartsWith("data:image/png;base64,", visionMessage.ImageDataUrls![0]);
        Assert.Contains("m_count", visionMessage.Content);
        Assert.Contains("Return ONLY one JSON object", visionMessage.Content);
        Assert.DoesNotContain(env.Store.Dashboards, item => item.Id == definition["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Create_dashboard_from_image_reuses_the_cached_spec_for_mapping_corrections()
    {
        using var env = new TestEnv();
        const string visionSpec = """
            {"title":"销售看板","style":{"primary":"#2563eb"},"rows":[{"cards":[
              {"role":"kpi","title":"销售额","span":6},
              {"role":"kpi","title":"订单数","span":6}
            ]}]}
            """;
        var vision = new ScriptedClient(new AgentCompletion { Content = visionSpec });
        var (catalog, uploads) = ImageCatalog(env, vision);
        var saved = uploads.Save(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0 }, ".jpg");
        var uploadJson = $$"""{"uploadId":"{{saved.UploadId}}"}""";

        var first = await RunTool(catalog, "create_dashboard_from_image", uploadJson);
        var firstCards = first.Artifact!.Data!["definition"]!["canvases"]![0]!["cards"]!.AsArray();
        Assert.Equal(2, firstCards.Count);
        Assert.All(firstCards, node => Assert.Equal("text", node!["type"]!.GetValue<string>()));
        Assert.Contains("\"unmapped\":[\"销售额\",\"订单数\"]", first.Content);

        // Mapping corrections rebind the regions without calling the vision model again.
        var second = await RunTool(catalog, "create_dashboard_from_image",
            "{\"uploadId\":\"" + saved.UploadId + "\",\"mapping\":{\"销售额\":\"m_qty\",\"订单数\":\"m_count\"}}");
        Assert.Single(vision.Calls);
        var secondCards = second.Artifact!.Data!["definition"]!["canvases"]![0]!["cards"]!.AsArray();
        var sales = secondCards.Single(node => node!["title"]!.GetValue<string>() == "销售额")!;
        var orders = secondCards.Single(node => node!["title"]!.GetValue<string>() == "订单数")!;
        Assert.Equal("metric", sales["type"]!.GetValue<string>());
        Assert.Equal("m_qty", sales["metricId"]!.GetValue<string>());
        Assert.Equal("m_count", orders["metricId"]!.GetValue<string>());
        Assert.Contains("\"unmapped\":[]", second.Content);

        // Unknown ids, missing uploads, bad vision output and an unconfigured vision model give clear errors.
        var badMapping = await Assert.ThrowsAsync<InvalidOperationException>(() => RunTool(catalog,
            "create_dashboard_from_image", "{\"uploadId\":\"" + saved.UploadId + "\",\"mapping\":{\"销售额\":\"m_nope\"}}"));
        Assert.Contains("mapping 里的 id 不存在", badMapping.Message);

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => RunTool(catalog,
            "create_dashboard_from_image", """{"uploadId":"img_doesnotexist123"}"""));
        Assert.Contains("图片附件不存在或已过期", missing.Message);

        var noVision = ImageCatalog(env, new ScriptedClient(), configured: false).Catalog;
        var unconfigured = await Assert.ThrowsAsync<InvalidOperationException>(() => RunTool(noVision,
            "create_dashboard_from_image", uploadJson));
        Assert.Contains("未配置视觉模型", unconfigured.Message);

        var badOutput = ImageCatalog(env, new ScriptedClient(new AgentCompletion { Content = "I cannot read this image." })).Catalog;
        var fresh = uploads.Save(new byte[] { 0x89, 0x50, 0x4E, 0x47, 9, 9 }, ".png");
        var parseError = await Assert.ThrowsAsync<InvalidOperationException>(() => RunTool(badOutput,
            "create_dashboard_from_image", $$"""{"uploadId":"{{fresh.UploadId}}"}"""));
        Assert.Contains("设计 JSON", parseError.Message);
    }

    [Fact]
    public async Task Runner_retries_when_the_model_claims_a_draft_card_without_calling_a_tool()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        var definition = JsonNode.Parse("""
            {"id":"dash_gmv_waterfall","name":"GMV 瀑布","project":"测试项目","width":1200,"height":700,
             "canvases":[{"id":"cv_1","name":"GMV 瀑布","isStart":true,"cards":[
               {"id":"c_waterfall","type":"chart","title":"GMV 瀑布","x":0,"y":0,"w":1200,"h":420,
                "chartType":"waterfall","metricIds":["m_count","m_qty"]}
             ]}]}
            """)!;
        var arguments = JsonSerializer.Serialize(new
        {
            kind = "dashboard",
            summary = "含瀑布图卡片",
            definition
        });
        var client = new ScriptedClient(
            new AgentCompletion
            {
                Content = "## 瀑布图看板草稿 `dash_gmv_waterfall`\n\n已生成看板草稿卡片（**未保存**，请在卡片上点「Save」确认）。"
            },
            new AgentCompletion
            {
                ToolCalls =
                {
                    new AgentToolCall { Id = "call_1", Name = "draft_definition", Arguments = arguments }
                }
            },
            new AgentCompletion { Content = "已生成看板草稿卡片，请点击「确认并保存」。" });
        var runner = new AgentRunner(client, catalog, new AgentOptions { Model = "scripted-model", MaxSteps = 3 });

        var result = await runner.RunAsync("用这三个指标，加一个瀑布图卡片");

        var artifact = Assert.IsType<AgentArtifact>(Assert.Single(result.Artifacts));
        Assert.Equal("definitionDraft", artifact.Kind);
        Assert.Equal("dashboard", artifact.Data!["definitionKind"]!.GetValue<string>());
        Assert.Equal("dash_gmv_waterfall", artifact.Data!["definition"]!["id"]!.GetValue<string>());
        Assert.Equal(3, client.Calls.Count);
        // The corrective message is appended as the last user message before the retry.
        var retryCall = client.Calls[1];
        Assert.Equal("user", retryCall[^1].Role);
        Assert.Contains("no such card was returned", retryCall[^1].Content);
        // The retry still offers tools so the model can call draft_definition.
        Assert.NotEmpty(client.ToolLists[1]);
    }

    [Fact]
    public async Task Runner_dedupes_test_and_draft_cards_and_always_returns_a_save_card()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        var definitionJson = """{"id":"m_card_turn","name":"每轮可保存","project":"测试项目","sourceId":"ds_test","agg":"count"}""";
        var client = new ScriptedClient(
            new AgentCompletion
            {
                ToolCalls =
                {
                    new AgentToolCall
                    {
                        Id = "call_1", Name = "test_definition",
                        Arguments = $$"""{"kind":"metric","definition":{{definitionJson}}}"""
                    },
                    new AgentToolCall
                    {
                        Id = "call_2", Name = "draft_definition",
                        Arguments = $$"""{"kind":"metric","summary":"最终版本","definition":{{definitionJson}}}"""
                    }
                }
            },
            new AgentCompletion { Content = "已生成最新草稿，请点击保存或取消。" });
        var runner = new AgentRunner(client, catalog, new AgentOptions { Model = "scripted-model", MaxSteps = 3 });

        var first = await runner.RunAsync("生成一个指标");
        var firstDraft = Assert.Single(first.Artifacts);
        Assert.Equal("definitionDraft", firstDraft.Kind);
        Assert.Equal("最终版本", firstDraft.Summary);

        // A later turn that only validates the revised definition still produces a fresh save card.
        var revisedJson = """{"id":"m_card_turn","name":"每轮可保存 v2","project":"测试项目","sourceId":"ds_test","agg":"count"}""";
        var secondClient = new ScriptedClient(
            new AgentCompletion
            {
                ToolCalls =
                {
                    new AgentToolCall
                    {
                        Id = "call_3", Name = "test_definition",
                        Arguments = $$"""{"kind":"metric","definition":{{revisedJson}}}"""
                    }
                }
            },
            new AgentCompletion { Content = "已更新指标定义。" });
        var secondRunner = new AgentRunner(secondClient, catalog, new AgentOptions { Model = "scripted-model", MaxSteps = 3 });
        var second = await secondRunner.RunAsync("改成 v2");
        var secondDraft = Assert.IsType<AgentArtifact>(Assert.Single(second.Artifacts));
        Assert.Equal("definitionDraft", secondDraft.Kind);
        Assert.Equal("m_card_turn", secondDraft.Data!["definition"]!["id"]!.GetValue<string>());
        Assert.Equal("每轮可保存 v2", secondDraft.Title);
    }

    [Fact]
    public void Prompt_asks_template_drafts_for_vivid_copy_with_placeholders_not_hardcoded_numbers()
    {
        var prompt = AgentPrompt.Build();
        Assert.Contains("polished business report", prompt);
        Assert.Contains("executive summary", prompt);
        Assert.Contains("lead-in sentence", prompt);
        Assert.Contains("NEVER hard-code numbers", prompt);
        Assert.Contains("{{chart:<type>|<metricIds>|<title>}}", prompt);
    }

    [Fact]
    public async Task Docx_template_draft_chart_directive_becomes_a_native_word_chart()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;

        var result = await RunTool(catalog, "create_template_draft", JsonSerializer.Serialize(new
        {
            title = "图表报告",
            format = "docx",
            content = "# 报告\n\n{{chart:bar|m_by_cat|类别数量}}\n\n正文段落"
        }));
        var artifact = Assert.IsType<AgentArtifact>(result.Artifact);
        Assert.Equal("templateDraft", artifact.Kind);
        var binary = Convert.FromBase64String(artifact.Data!["base64"]!.GetValue<string>());

        using var stream = new MemoryStream(binary);
        using var document = WordprocessingDocument.Open(stream, false);
        var chart = Assert.Single(document.MainDocumentPart!.ChartParts);
        using var chartStream = chart.GetStream(FileMode.Open, FileAccess.Read);
        var xml = System.Xml.Linq.XDocument.Load(chartStream);
        System.Xml.Linq.XNamespace c = "http://schemas.openxmlformats.org/drawingml/2006/chart";
        Assert.Equal("{{m:m_by_cat}}",
            xml.Descendants(c + "ser").Single().Element(c + "tx")!.Descendants(c + "v").First().Value);
    }

    [Fact]
    public async Task Docx_template_draft_applies_a_style_preset_and_rejects_unknown_styles()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;

        var result = await RunTool(catalog, "create_template_draft", JsonSerializer.Serialize(new
        {
            title = "商务周报",
            format = "docx",
            style = "warm",
            content = "## 一、概览\n\n| 指标 | 数值 |\n| --- | --- |\n| 记录数 | {{m:m_count}} |"
        }));
        var artifact = Assert.IsType<AgentArtifact>(result.Artifact);
        Assert.Equal("templateDraft", artifact.Kind);
        Assert.Equal("warm", artifact.Data!["style"]!.GetValue<string>());
        Assert.Contains("\"style\":\"warm\"", result.Content);
        var binary = Convert.FromBase64String(artifact.Data!["base64"]!.GetValue<string>());
        using (var stream = new MemoryStream(binary))
        using (var document = WordprocessingDocument.Open(stream, false))
        {
            var body = document.MainDocumentPart!.Document.Body!;
            var table = body.Descendants<Table>().Single();
            var headerCell = table.Elements<TableRow>().First().Elements<TableCell>().First();
            Assert.Equal("c2410c", headerCell.TableCellProperties!.GetFirstChild<Shading>()!.Fill!.Value);
            Assert.Contains("{{m:m_count}}", body.InnerText);
        }

        var bad = await Assert.ThrowsAsync<InvalidOperationException>(() => RunTool(catalog, "create_template_draft",
            JsonSerializer.Serialize(new { title = "x", format = "docx", content = "正文", style = "neon" })));
        Assert.Contains("模板风格只支持", bad.Message);

        // HTML drafts ignore the style parameter.
        var html = await RunTool(catalog, "create_template_draft", JsonSerializer.Serialize(new
        {
            title = "h", format = "html", content = "<p>{{metric.m_count}}</p>", style = "warm"
        }));
        Assert.Null(html.Artifact!.Data!["style"]);
    }

    [Fact]
    public async Task Metric_snapshot_tools_list_and_compute_real_history_with_rls_scope()
    {
        using var env = new TestEnv();
        var security = new RowSecurityContext { Role = "analyst" };
        var xlsx = new XlsxService(env.Files, env.Store, security);
        var metrics = new MetricEngine(env.Store, xlsx);
        var tables = new TableEngine(env.Store, xlsx);
        var snapshots = new MetricSnapshotStore(Path.Combine(env.Root, "agent-metric-snapshots"));
        var catalog = new AgentToolCatalog(env.Store, xlsx, metrics, tables, null, null, null, snapshots, security);

        MetricSnapshot Point(string id, string name, DateTime asOf, double value, string? role = "analyst") => new()
        {
            Id = id, Project = "默认项目", Name = name, AsOf = asOf, CreatedAt = asOf.AddHours(9),
            RowSecurityRole = role,
            Metrics =
            {
                ["m_count"] = new MetricSnapshotValue
                {
                    MetricId = "m_count", Name = "记录数", Value = value,
                    Display = value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
                }
            }
        };
        snapshots.Save(Point("ms_jan", "一月快照", new DateTime(2026, 1, 31), 10));
        snapshots.Save(Point("ms_feb", "二月快照", new DateTime(2026, 2, 28), 15));
        snapshots.Save(Point("ms_mar", "三月快照", new DateTime(2026, 3, 31), 12));
        snapshots.Save(Point("ms_hidden", "隐藏快照", new DateTime(2026, 2, 15), 999, role: "other"));

        var list = await RunTool(catalog, "list_metric_snapshots", """{"metric":"记录数"}""");
        Assert.Contains("\"count\":3", list.Content);
        Assert.DoesNotContain("隐藏快照", list.Content);
        Assert.DoesNotContain("ms_hidden", list.Content);

        var result = await RunTool(catalog, "get_metric_history", """{"metrics":["m_count"]}""");
        using var document = JsonDocument.Parse(result.Content);
        var metricsPayload = document.RootElement.GetProperty("metrics");
        Assert.Equal(1, metricsPayload.GetArrayLength());
        var history = metricsPayload[0];
        Assert.Equal(3, history.GetProperty("quality").GetProperty("presentCount").GetInt32());
        Assert.Equal(3, history.GetProperty("points").GetArrayLength());
        var summary = history.GetProperty("summary");
        Assert.Equal(2, summary.GetProperty("delta").GetDouble());
        Assert.Equal(15, summary.GetProperty("maxValue").GetDouble());
        Assert.Equal(5, summary.GetProperty("maxRise").GetProperty("delta").GetDouble());
        Assert.Equal(-3, summary.GetProperty("maxDrop").GetProperty("delta").GetDouble());
        Assert.Equal("up", summary.GetProperty("trendDirection").GetString());

        var artifact = Assert.IsType<AgentArtifact>(result.Artifact);
        Assert.Equal("dataResult", artifact.Kind);
        Assert.Equal("指标历史", artifact.Title);
        Assert.NotNull(artifact.Data!["rows"]);
    }

    [Fact]
    public async Task Metric_history_tool_keeps_model_content_valid_and_within_budget()
    {
        using var env = new TestEnv();
        var security = new RowSecurityContext();
        var xlsx = new XlsxService(env.Files, env.Store, security);
        var metrics = new MetricEngine(env.Store, xlsx);
        var tables = new TableEngine(env.Store, xlsx);
        var snapshots = new MetricSnapshotStore(Path.Combine(env.Root, "agent-history-budget"));
        var options = new AgentOptions { MaxToolResultChars = 6000 };
        var catalog = new AgentToolCatalog(env.Store, xlsx, metrics, tables, options, null, null, snapshots, security);

        for (var i = 0; i < 30; i++)
        {
            var date = new DateTime(2026, 1, 1).AddDays(i);
            snapshots.Save(new MetricSnapshot
            {
                Id = $"ms_{i:00}", Project = "默认项目", Name = $"快照 {i:00}", AsOf = date,
                CreatedAt = date.AddHours(9),
                Metrics =
                {
                    ["m_count"] = new MetricSnapshotValue
                    {
                        MetricId = "m_count", Name = "记录数", Value = (double)(i * 10),
                        Display = (i * 10).ToString()
                    }
                }
            });
        }

        var result = await RunTool(catalog, "get_metric_history", """{"metrics":["m_count"],"limit":50}""");

        Assert.True(result.Content.Length <= 6000, $"content length {result.Content.Length}");
        using var document = JsonDocument.Parse(result.Content); // still valid JSON, not a truncated blob
        var metric = document.RootElement.GetProperty("metrics")[0];
        Assert.Equal(30, metric.GetProperty("quality").GetProperty("snapshotCount").GetInt32());
        Assert.True(metric.GetProperty("pointsOmitted").GetInt32() > 0);
        var summary = metric.GetProperty("summary");
        Assert.Equal(290, summary.GetProperty("delta").GetDouble()); // summary still covers the full history
        Assert.Equal(30, summary.GetProperty("validPoints").GetInt32());
        Assert.Equal("up", summary.GetProperty("trendDirection").GetString());

        // The artifact table still carries the per-snapshot rows for the user to inspect.
        var artifact = Assert.IsType<AgentArtifact>(result.Artifact);
        Assert.Equal(30, artifact.Data!["rows"]!.AsArray().Count);
    }

    // ---------------------------------------------------------------- OpenAI-compatible client

    [Fact]
    public async Task OpenAi_compatible_client_sends_tools_and_parses_tool_calls()
    {
        const string response = """
        {"choices":[{"message":{"role":"assistant","content":null,"tool_calls":[{"id":"call_abc","type":"function","function":{"name":"run_query","arguments":"{\"sourceIds\":[\"ds_test\"],\"sql\":\"SELECT 1\"}"}}]},"finish_reason":"tool_calls"}]}
        """;
        var handler = new StubHandler(response);
        var options = new AgentOptions
        {
            BaseUrl = "http://localhost:1234/v1/", ApiKey = "test-key", Model = "test-model", Temperature = 0.1
        };
        var client = new OpenAiCompatibleChatClient(new HttpClient(handler), options);

        var completion = await client.CompleteAsync(
            new[] { AgentChatMessage.System("system"), AgentChatMessage.User("hello") },
            new[] { new AgentToolSpec { Name = "run_query", Description = "run sql", ParametersJson = "{\"type\":\"object\"}" } });

        var call = Assert.Single(completion.ToolCalls);
        Assert.Equal("call_abc", call.Id);
        Assert.Equal("run_query", call.Name);
        Assert.Equal("""{"sourceIds":["ds_test"],"sql":"SELECT 1"}""", call.Arguments);
        Assert.Equal("tool_calls", completion.FinishReason);
        Assert.Equal("Bearer test-key", handler.Authorization);
        Assert.Equal("http://localhost:1234/v1/chat/completions", handler.Uri!.ToString());
        Assert.Contains("\"model\":\"test-model\"", handler.RequestBody);
        Assert.Contains("\"tools\":[", handler.RequestBody);
        Assert.Contains("\"tool_choice\":\"auto\"", handler.RequestBody);
        Assert.Contains("\"description\":\"run sql\"", handler.RequestBody);
        Assert.DoesNotContain("reasoning_effort", handler.RequestBody);
    }

    [Fact]
    public async Task OpenAi_compatible_client_sends_configured_reasoning_effort()
    {
        const string response = """{"choices":[{"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}""";
        var handler = new StubHandler(response);
        var client = new OpenAiCompatibleChatClient(new HttpClient(handler),
            new AgentOptions { BaseUrl = "http://127.0.0.1:11434/v1", Model = "qwen3.5:4b", ReasoningEffort = "none" });

        var completion = await client.CompleteAsync(
            new[] { AgentChatMessage.User("hi") }, Array.Empty<AgentToolSpec>());

        Assert.Equal("ok", completion.Content);
        Assert.Contains("\"reasoning_effort\":\"none\"", handler.RequestBody);
    }

    [Theory]
    [InlineData("http://127.0.0.1:11434", "http://127.0.0.1:11434/v1/chat/completions")]
    [InlineData("http://127.0.0.1:11434/", "http://127.0.0.1:11434/v1/chat/completions")]
    [InlineData("http://127.0.0.1:11434/v1", "http://127.0.0.1:11434/v1/chat/completions")]
    [InlineData("http://127.0.0.1:11434/v1/", "http://127.0.0.1:11434/v1/chat/completions")]
    [InlineData("http://127.0.0.1:11434/v1/chat/completions", "http://127.0.0.1:11434/v1/chat/completions")]
    [InlineData("https://gateway.example/openai/v1", "https://gateway.example/openai/v1/chat/completions")]
    public void OpenAi_compatible_endpoint_resolves_root_and_v1_base_urls(string baseUrl, string expected)
    {
        Assert.Equal(expected, OpenAiCompatibleChatClient.ResolveChatCompletionsUrl(baseUrl));
    }

    [Fact]
    public async Task OpenAi_compatible_client_accepts_bare_ollama_root_url()
    {
        var handler = new StubHandler(
            """{"choices":[{"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}""");
        var client = new OpenAiCompatibleChatClient(new HttpClient(handler),
            new AgentOptions { BaseUrl = "http://127.0.0.1:11434", Model = "qwen3.5:4b" });

        var completion = await client.CompleteAsync(
            new[] { AgentChatMessage.User("hi") }, Array.Empty<AgentToolSpec>());

        Assert.Equal("ok", completion.Content);
        Assert.Equal("http://127.0.0.1:11434/v1/chat/completions", handler.Uri!.ToString());
    }

    [Fact]
    public async Task OpenAi_compatible_client_explains_context_length_errors()
    {
        const string response = """{"error":{"message":"the prompt is longer than the context length currently available to the model; shorten the prompt, adjust the context length in settings, or use a model with a longer context length","type":"invalid_request_error"}}""";
        var handler = new StubHandler(response, HttpStatusCode.BadRequest);
        var client = new OpenAiCompatibleChatClient(new HttpClient(handler),
            new AgentOptions { BaseUrl = "http://127.0.0.1:11434/v1", Model = "qwen3.5:4b" });

        var error = await Assert.ThrowsAsync<AgentException>(() =>
            client.CompleteAsync(new[] { AgentChatMessage.User("hi") }, Array.Empty<AgentToolSpec>()));

        Assert.Contains("上下文长度不足", error.Message);
        Assert.Contains("OLLAMA_CONTEXT_LENGTH=32768", error.Message);
        Assert.Equal(400, error.StatusCode);
    }

    [Fact]
    public async Task Agent_runner_caps_tool_result_content_sent_to_model()
    {
        using var env = new TestEnv();
        var catalog = Catalog(env).Catalog;
        var client = new ScriptedClient(
            new AgentCompletion
            {
                ToolCalls =
                {
                    new AgentToolCall
                    {
                        Id = "call_big",
                        Name = "run_query",
                        Arguments = """{"sourceIds":["ds_test"],"sql":"SELECT * FROM \"ds_test\"","limit":100}"""
                    }
                }
            },
            new AgentCompletion { Content = "完成" });
        var runner = new AgentRunner(client, catalog,
            new AgentOptions { Model = "scripted-model", MaxSteps = 3, MaxToolResultChars = 40 });

        var result = await runner.RunAsync("查询");

        Assert.Equal("完成", result.Reply);
        var toolMessage = Assert.Single(client.Calls[1], message => message.Role == "tool");
        Assert.Equal(40, toolMessage.Content!.Length);
        Assert.EndsWith("…", toolMessage.Content);
    }

    [Fact]
    public async Task OpenAi_compatible_client_turns_provider_errors_into_agent_errors()
    {
        var handler = new StubHandler("""{"error":{"message":"invalid api key"}}""");
        var client = new OpenAiCompatibleChatClient(new HttpClient(handler),
            new AgentOptions { BaseUrl = "http://localhost:1234/v1", Model = "test-model" });

        var error = await Assert.ThrowsAsync<AgentException>(() =>
            client.CompleteAsync(new[] { AgentChatMessage.User("hi") }, Array.Empty<AgentToolSpec>()));
        Assert.Contains("invalid api key", error.Message);
    }

    [Fact]
    public async Task OpenAi_compatible_client_sends_custom_headers_and_the_session_id_header()
    {
        var handler = new StubHandler("""{"choices":[{"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}""");
        var options = new AgentOptions
        {
            BaseUrl = "http://localhost:1234/v1",
            Model = "test-model",
            Headers = new Dictionary<string, string>
            {
                ["X-Tenant"] = "acme",
                ["X-Custom-Trace"] = "trace-1"
            }
        };
        var client = new OpenAiCompatibleChatClient(new HttpClient(handler), options);

        var completion = await client.CompleteAsync(
            new[] { AgentChatMessage.User("hi") }, Array.Empty<AgentToolSpec>(),
            cancellationToken: default, sessionId: "ses_abc123");

        Assert.Equal("ok", completion.Content);
        Assert.Equal("acme", handler.Headers["X-Tenant"]);
        Assert.Equal("trace-1", handler.Headers["X-Custom-Trace"]);
        Assert.Equal("ses_abc123", handler.Headers["x-opencode-session"]);
    }

    [Fact]
    public async Task Session_header_name_is_configurable_and_can_be_disabled()
    {
        const string response = """{"choices":[{"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}""";
        var handler = new StubHandler(response);
        var options = new AgentOptions
        {
            BaseUrl = "http://localhost:1234/v1", Model = "test-model", SessionHeaderName = "x-my-session"
        };
        var client = new OpenAiCompatibleChatClient(new HttpClient(handler), options);
        await client.CompleteAsync(new[] { AgentChatMessage.User("hi") }, Array.Empty<AgentToolSpec>(), sessionId: "ses_1");
        Assert.Equal("ses_1", handler.Headers["x-my-session"]);
        Assert.False(handler.Headers.ContainsKey("x-opencode-session"));

        var disabledHandler = new StubHandler(response);
        var disabledOptions = new AgentOptions
        {
            BaseUrl = "http://localhost:1234/v1", Model = "test-model", SessionHeaderName = ""
        };
        var disabledClient = new OpenAiCompatibleChatClient(new HttpClient(disabledHandler), disabledOptions);
        await disabledClient.CompleteAsync(new[] { AgentChatMessage.User("hi") }, Array.Empty<AgentToolSpec>(), sessionId: "ses_1");
        Assert.False(disabledHandler.Headers.ContainsKey("x-opencode-session"));
        Assert.False(disabledHandler.Headers.ContainsKey("x-my-session"));
    }

    [Fact]
    public async Task Custom_header_values_cannot_contain_line_breaks()
    {
        var handler = new StubHandler("{}");
        var options = new AgentOptions
        {
            BaseUrl = "http://localhost:1234/v1",
            Model = "test-model",
            Headers = new Dictionary<string, string> { ["X-Bad"] = "a\r\nInjected: yes" }
        };
        var client = new OpenAiCompatibleChatClient(new HttpClient(handler), options);

        await Assert.ThrowsAsync<AgentException>(() =>
            client.CompleteAsync(new[] { AgentChatMessage.User("hi") }, Array.Empty<AgentToolSpec>()));
        Assert.Equal("", handler.RequestBody); // rejected before the HTTP request is sent
    }

    [Fact]
    public async Task Agent_runner_reuses_the_conversation_session_id_for_every_model_call()
    {
        using var env = new TestEnv();
        var client = new ScriptedClient(
            new AgentCompletion
            {
                ToolCalls = { new AgentToolCall { Id = "call_1", Name = "list_definitions", Arguments = "{\"kind\":\"metric\"}" } }
            },
            new AgentCompletion { Content = "完成" });
        var runner = new AgentRunner(client, Catalog(env).Catalog, new AgentOptions { Model = "scripted-model", MaxSteps = 3 });

        var result = await runner.RunAsync("列出度量值", sessionId: "ses_conv_42");

        Assert.Equal("ses_conv_42", result.SessionId);
        Assert.Equal(2, client.SessionIds.Count);
        Assert.All(client.SessionIds, id => Assert.Equal("ses_conv_42", id));
    }
}
