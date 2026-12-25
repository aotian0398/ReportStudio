using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using ReportStudio.Agent;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Security;
using ReportStudio.Tables;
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
                Name = message.Name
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
        TestEnv env, string? role = null)
    {
        var security = new RowSecurityContext { Role = role };
        var xlsx = new XlsxService(env.Files, env.Store, security);
        var metrics = new MetricEngine(env.Store, xlsx);
        var tables = new TableEngine(env.Store, xlsx);
        return (new AgentToolCatalog(env.Store, xlsx, metrics, tables), xlsx, metrics, tables);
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

        Assert.Equal(9, catalog.Tools.Count);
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
