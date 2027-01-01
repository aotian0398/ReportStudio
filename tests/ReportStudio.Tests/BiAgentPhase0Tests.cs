using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ReportStudio.Agent;
using ReportStudio.BiAgent;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Phase 0 seams of the enterprise plan: host stores / audit / principal / tool authorization,
/// the Microsoft.Extensions.AI adapters and the local file stores.
/// </summary>
public class BiAgentPhase0Tests
{
    private static BiConfig TestConfig() => new()
    {
        Model = "fake-model",
        BaseUrl = "http://127.0.0.1:9/v1",
        ApiKey = "test-key",
        Autonomy = BiAutonomy.Auto,
        Formats = new List<string> { "html", "docx" },
        MaxSteps = 10,
        TimeoutSeconds = 30
    };

    private static string PlanArgs() => JsonSerializer.Serialize(new
    {
        title = "1 月销售分析",
        period = "2026-01-01 至 2026-01-31",
        scope = "区域销售表现",
        metrics = new[] { new { name = "总金额", definition = "SUM(amount)" } },
        sections = new[] { new { title = "概览", content = "KPI" } }
    });

    [Fact]
    public async Task Host_uses_injected_stores_audit_principal_and_tool_authorizer()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var client = new ScriptedChatClient(new[]
            {
                BiAgentTestKit.ToolCall("submit_report_plan", PlanArgs()),
                BiAgentTestKit.Final("已完成。")
            });
            var runs = new MemoryRunStore();
            var sessions = new MemorySessionStore();
            var audit = new RecordingAuditSink();
            var principal = new FixedPrincipalAccessor(new BiPrincipal
            {
                Id = "u_1001",
                Name = "张三",
                TenantId = "tenant_a",
                Roles = new[] { "viewer" }
            });
            var services = new BiHostServices
            {
                Runs = runs,
                Sessions = sessions,
                Audit = audit,
                Principal = principal,
                ToolAuthorizer = new FixedToolAuthorizer("submit_report_plan", "需要报告作者角色。")
            };
            var host = new BiAgentHost(root, chatFactory: _ => client, configOverride: TestConfig(),
                services: services);

            var record = await host.RunAndWaitAsync(new BiRunStartRequest { Prompt = "出个 1 月销售报告" }, null);

            Assert.Equal(BiRunStatus.Succeeded, record.Status);
            Assert.Equal("已完成。", record.Reply);
            Assert.NotEmpty(runs.Saved);
            Assert.NotEmpty(sessions.Saved);
            Assert.Contains(runs.Saved, item => item.Id == record.Id && item.Status == BiRunStatus.Succeeded);

            // The denied tool reached the model as an error tool result and was shown as a failed step.
            var toolMessage = Assert.Single(client.Received[1], message => message.Role == "tool");
            Assert.Contains("需要报告作者角色", toolMessage.Content);
            var step = Assert.Single(record.Steps);
            Assert.Equal("error", step.Status);
            Assert.Equal("submit_report_plan", step.Name);

            Assert.Contains(audit.Events, item => item.Action == "run.start" && item.ActorId == "u_1001" &&
                                                  item.TenantId == "tenant_a" && item.TargetId == record.Id);
            Assert.Contains(audit.Events, item => item.Action == "tool.call" && item.TargetId == "submit_report_plan" &&
                                                  item.Outcome == "error" && item.ActorId == "u_1001");
            Assert.Contains(audit.Events, item => item.Action == "run.finish" && item.Outcome == BiRunStatus.Succeeded);

            // Credentials never appear in audit records.
            var serialized = JsonSerializer.Serialize(audit.Events);
            Assert.DoesNotContain("test-key", serialized);

            // A new host backed by the same stores still sees the run and the session history.
            var restarted = new BiAgentHost(root,
                chatFactory: _ => new ScriptedChatClient(Array.Empty<AgentCompletion>()),
                configOverride: TestConfig(),
                services: new BiHostServices { Runs = runs, Sessions = sessions, Audit = audit });
            var loadedRun = Assert.Single(restarted.ListRuns());
            Assert.Equal(record.Id, loadedRun.Id);
            var loadedSession = Assert.Single(restarted.ListSessions());
            Assert.Contains(loadedSession.Messages, message => message.Role == "user" && message.Content == "出个 1 月销售报告");
            Assert.Contains(loadedSession.Messages, message => message.Role == "assistant" && message.Content == "已完成。");
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public void Host_audits_settings_updates_without_values_or_keys()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var audit = new RecordingAuditSink();
            var host = new BiAgentHost(root, configOverride: TestConfig(),
                services: new BiHostServices { Audit = audit });
            host.UpdateSettings(new BiSettingsUpdate
            {
                Model = "new-model",
                ApiKey = "sk-super-secret",
                ClearEmbeddingApiKey = true,
                Autonomy = BiAutonomy.ConfirmPlan
            });

            var entry = Assert.Single(audit.Events, item => item.Action == "settings.update");
            var fields = Assert.IsAssignableFrom<IEnumerable<string>>(entry.Detail!["fields"]);
            Assert.Equal(new[] { "model", "apiKey", "clearEmbeddingApiKey", "autonomy" }, fields.ToArray());
            var serialized = JsonSerializer.Serialize(entry);
            Assert.DoesNotContain("sk-super-secret", serialized);
            Assert.DoesNotContain("new-model", serialized);
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public async Task Runner_authorizer_can_deny_any_tool_and_audit_records_the_outcome()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var client = new ScriptedChatClient(new[]
            {
                BiAgentTestKit.ToolCall("submit_report_plan", PlanArgs()),
                BiAgentTestKit.ToolCall("kb_search", "{\"query\":\"销售\"}", "call_2"),
                BiAgentTestKit.Final("结束。")
            });
            var audit = new RecordingAuditSink();
            var workspace = BiWorkspace.Open(root, TestConfig(), client);
            var runner = new BiAgentRunner(workspace, new FixedToolAuthorizer("kb_search", "知识库只读，禁止检索。"),
                audit, new FixedPrincipalAccessor(new BiPrincipal { Id = "u_2", Name = "李四" }));

            var result = await runner.RunAsync(new BiTurnRequest
            {
                RunId = "run_phase0",
                Prompt = "出报告",
                Autonomy = BiAutonomy.Auto,
                Formats = new List<string> { "html" },
                OutputDir = Path.Combine(root, "output", "run_phase0"),
                SessionId = "ses_phase0"
            });

            Assert.Equal("结束。", result.Reply);
            var planStep = Assert.Single(result.Steps, step => step.Name == "submit_report_plan");
            Assert.Equal("ok", planStep.Status);
            var deniedStep = Assert.Single(result.Steps, step => step.Name == "kb_search");
            Assert.Equal("error", deniedStep.Status);
            var toolMessage = Assert.Single(client.Received[2], message => message.Role == "tool" && message.Name == "kb_search");
            Assert.Contains("知识库只读", toolMessage.Content);

            Assert.Equal(2, audit.Events.Count(item => item.Action == "tool.call" && item.ActorId == "u_2"));
            Assert.Contains(audit.Events, item => item.Action == "tool.call" && item.TargetId == "kb_search" &&
                                                  item.Outcome == "error" &&
                                                  Assert.IsType<string>(item.Detail!["runId"]) == "run_phase0");
            Assert.Contains(audit.Events, item => item.Action == "tool.call" && item.TargetId == "submit_report_plan" &&
                                                  item.Outcome == "ok");
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public void File_run_store_roundtrips_marks_interrupted_runs_failed_and_skips_corrupt_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "runs-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileBiRunStore(dir);
            store.Save(new BiRunRecord { Id = "run_done", Status = BiRunStatus.Succeeded, Prompt = "p" });
            store.Save(new BiRunRecord { Id = "run_running", Status = BiRunStatus.Running, Prompt = "q" });
            store.Save(new BiRunRecord { Id = "run_waiting", Status = BiRunStatus.AwaitingConfirmation, Prompt = "r" });
            File.WriteAllText(Path.Combine(dir, "broken.json"), "{not json");

            var loaded = new FileBiRunStore(dir).Load().ToDictionary(item => item.Id);

            Assert.Equal(3, loaded.Count);
            Assert.Equal(BiRunStatus.Succeeded, loaded["run_done"].Status);
            Assert.Equal(BiRunStatus.Failed, loaded["run_running"].Status);
            Assert.Contains("重启", loaded["run_running"].Error);
            Assert.Equal(BiRunStatus.Failed, loaded["run_waiting"].Status);
            // The failed status is persisted so the next load is stable.
            var again = new FileBiRunStore(dir).Load().ToDictionary(item => item.Id);
            Assert.Equal(BiRunStatus.Failed, again["run_running"].Status);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void File_session_store_roundtrips_and_tolerates_corruption()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "sessions-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "sessions.json");
            var store = new FileBiSessionStore(file);
            Assert.Empty(store.Load());
            store.Save(new List<BiSession>
            {
                new()
                {
                    Id = "ses_1",
                    Title = "销售报告",
                    Messages = { new BiSessionMessage { Role = "user", Content = "出个报告", RunId = "run_1" } },
                    RunIds = { "run_1" }
                }
            });
            var loaded = Assert.Single(new FileBiSessionStore(file).Load());
            Assert.Equal("ses_1", loaded.Id);
            Assert.Equal("出个报告", Assert.Single(loaded.Messages).Content);
            Assert.Equal("run_1", Assert.Single(loaded.RunIds));

            File.WriteAllText(file, "not-json");
            Assert.Empty(new FileBiSessionStore(file).Load());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task Chat_adapters_roundtrip_messages_tools_images_and_session_id()
    {
        var inner = new RecordingChatClient(new AgentCompletion
        {
            Content = "好的",
            FinishReason = "tool_calls",
            ToolCalls =
            {
                new AgentToolCall { Id = "call_9", Name = "draft_definition", Arguments = "{\"kind\":\"metric\",\"n\":1}" }
            }
        });
        IChatCompletionClient roundtrip = new ChatClientCompletionAdapter(new CoreChatClientAdapter(inner), "roundtrip-model");
        var image = "data:image/png;base64," + Convert.ToBase64String(new byte[] { 1, 2, 3 });
        var messages = new List<AgentChatMessage>
        {
            AgentChatMessage.System("系统提示"),
            AgentChatMessage.UserWithImages("看这张图", new[] { image }),
            AgentChatMessage.Assistant("先查一下", new List<AgentToolCall>
            {
                new() { Id = "call_1", Name = "db_query", Arguments = "{\"sql\":\"select 1\"}" }
            }),
            AgentChatMessage.Tool("call_1", "db_query", "{\"rows\":[[1]]}")
        };
        var specs = new List<AgentToolSpec>
        {
            new()
            {
                Name = "db_query",
                Description = "运行只读 SQL",
                ParametersJson = "{\"type\":\"object\",\"properties\":{\"sql\":{\"type\":\"string\"}},\"required\":[\"sql\"]}"
            }
        };

        var completion = await roundtrip.CompleteAsync(messages, specs, CancellationToken.None, "ses_abc");

        // Request side: what the innermost OpenAI-compatible client receives.
        Assert.Equal("roundtrip-model", roundtrip.Model);
        Assert.Equal("ses_abc", inner.LastSessionId);
        Assert.Equal(4, inner.Received.Count);
        Assert.Equal("system", inner.Received[0].Role);
        Assert.Equal("系统提示", inner.Received[0].Content);
        Assert.Equal("user", inner.Received[1].Role);
        Assert.Equal("看这张图", inner.Received[1].Content);
        Assert.Equal(image, Assert.Single(inner.Received[1].ImageDataUrls!));
        Assert.Equal("assistant", inner.Received[2].Role);
        Assert.Equal("先查一下", inner.Received[2].Content);
        var sentCall = Assert.Single(inner.Received[2].ToolCalls!);
        Assert.Equal("call_1", sentCall.Id);
        Assert.Equal("db_query", sentCall.Name);
        using (var document = JsonDocument.Parse(sentCall.Arguments))
            Assert.Equal("select 1", document.RootElement.GetProperty("sql").GetString());
        Assert.Equal("tool", inner.Received[3].Role);
        Assert.Equal("call_1", inner.Received[3].ToolCallId);
        Assert.Equal("db_query", inner.Received[3].Name);
        Assert.Equal("{\"rows\":[[1]]}", inner.Received[3].Content);
        var sentSpec = Assert.Single(inner.ReceivedTools);
        Assert.Equal("db_query", sentSpec.Name);
        Assert.Equal("运行只读 SQL", sentSpec.Description);
        using (var document = JsonDocument.Parse(sentSpec.ParametersJson))
        {
            Assert.Equal("object", document.RootElement.GetProperty("type").GetString());
            Assert.Equal("string", document.RootElement.GetProperty("properties").GetProperty("sql").GetProperty("type").GetString());
        }

        // Response side: the completion comes back intact through Microsoft.Extensions.AI types.
        Assert.Equal("好的", completion.Content);
        Assert.Equal("tool_calls", completion.FinishReason);
        var returnedCall = Assert.Single(completion.ToolCalls);
        Assert.Equal("call_9", returnedCall.Id);
        Assert.Equal("draft_definition", returnedCall.Name);
        using (var document = JsonDocument.Parse(returnedCall.Arguments))
        {
            Assert.Equal("metric", document.RootElement.GetProperty("kind").GetString());
            Assert.Equal(1, document.RootElement.GetProperty("n").GetInt32());
        }
    }

    [Fact]
    public async Task Core_chat_adapter_streams_completion_as_single_update_and_exposes_metadata()
    {
        var inner = new RecordingChatClient(new AgentCompletion { Content = "流式内容", FinishReason = "stop" });
        var client = new CoreChatClientAdapter(inner);

        Assert.Same(inner, client.GetService(typeof(IChatCompletionClient)));
        Assert.Same(client, client.GetService(typeof(IChatClient)));
        var metadata = Assert.IsType<ChatClientMetadata>(client.GetService(typeof(ChatClientMetadata)));
        Assert.Equal("recording-model", metadata.DefaultModelId);

        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in client.GetStreamingResponseAsync(new[] { new ChatMessage(ChatRole.User, "hi") }))
            updates.Add(update);
        var only = Assert.Single(updates);
        Assert.Equal("流式内容", only.Text);
        Assert.Equal("stop", only.FinishReason?.Value);
    }

    [Fact]
    public async Task Agent_tool_function_wraps_schema_and_executes_tool()
    {
        JsonElement? received = null;
        var tool = new AgentTool
        {
            Name = "echo_tool",
            Title = "回显",
            Description = "回显参数",
            ParametersJson = "{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\"}},\"required\":[\"text\"]}",
            Execute = (args, _) =>
            {
                received = args.Clone();
                return Task.FromResult(ToolJson.Ok(new { echoed = args.GetProperty("text").GetString() }));
            }
        };
        AIFunction function = new AgentToolFunction(tool);

        Assert.Equal("echo_tool", function.Name);
        Assert.Equal("回显参数", function.Description);
        Assert.Equal("string", function.JsonSchema.GetProperty("properties").GetProperty("text").GetProperty("type").GetString());

        var result = await function.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["text"] = "你好" }));
        var toolResult = Assert.IsType<AgentToolResult>(result);
        Assert.True(toolResult.Ok);
        Assert.Contains("你好", toolResult.Content);
        Assert.Equal("你好", received!.Value.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Embedding_adapter_and_pipeline_expose_vectors_and_metadata()
    {
        var inner = new FakeEmbeddingClient("fake-embed");
        var generator = new CoreEmbeddingGeneratorAdapter(inner);
        Assert.Equal("fake-embed", generator.Model);
        var metadata = Assert.IsType<EmbeddingGeneratorMetadata>(generator.GetService(typeof(EmbeddingGeneratorMetadata)));
        Assert.Equal("fake-embed", metadata.DefaultModelId);

        var generated = await generator.GenerateAsync(new[] { "销售", "物流" });
        Assert.Equal(2, generated.Count);
        Assert.Equal(FakeEmbeddingClient.Vector("销售"), generated[0].Vector.ToArray());
        Assert.Equal(FakeEmbeddingClient.Vector("物流"), generated[1].Vector.ToArray());

        var pipelineGenerator = BiAiPipeline.CreateEmbeddingGenerator(inner);
        var pipelined = await pipelineGenerator.GenerateAsync(new[] { "毛利" });
        Assert.Equal(FakeEmbeddingClient.Vector("毛利"), pipelined[0].Vector.ToArray());
    }

    [Fact]
    public async Task Ai_pipeline_wraps_existing_chat_client_and_reverse_adapter_plugs_it_into_the_loop()
    {
        var inner = new RecordingChatClient(new AgentCompletion { Content = "pong", FinishReason = "stop" });
        var pipeline = BiAiPipeline.CreateChatClient(inner);
        var response = await pipeline.GetResponseAsync(new[] { new ChatMessage(ChatRole.User, "ping") });
        Assert.Equal("pong", response.Text);

        // An IChatClient (here the pipeline) can be handed back to the existing loop contract.
        var completionClient = new ChatClientCompletionAdapter(pipeline, "fake-model");
        var completion = await completionClient.CompleteAsync(
            new[] { AgentChatMessage.User("ping") }, Array.Empty<AgentToolSpec>(), CancellationToken.None, "ses_x");
        Assert.Equal("pong", completion.Content);
        Assert.Equal("stop", completion.FinishReason);
        Assert.Equal("ses_x", inner.LastSessionId);
    }

    [Fact]
    public void Knowledge_uploads_dedupe_identical_content_and_skip_unsupported_files()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var audit = new RecordingAuditSink();
            var host = new BiAgentHost(root, configOverride: TestConfig(), services: new BiHostServices { Audit = audit });
            var glossary = Encoding.UTF8.GetBytes("# 销售口径\n\nGMV 指订单金额之和。\n");
            var rules = Encoding.UTF8.GetBytes("# 报告规则\n\n按自然月出报告。\n");

            var first = host.AddKnowledgeUploads(new[]
            {
                new BiKnowledgeUpload { Name = "glossary.md", Content = glossary },
                new BiKnowledgeUpload { Name = "..\\..\\evil.exe", Content = new byte[] { 1, 2, 3 } },
                new BiKnowledgeUpload { Name = "report-rules.md", Content = rules }
            });

            Assert.Equal(2, first.Count);
            Assert.Equal(new[] { "glossary.md", "report-rules.md" }, first.Added.OrderBy(item => item).ToArray());
            Assert.Contains(first.Skipped, item => item.Contains("evil.exe"));
            Assert.True(File.Exists(Path.Combine(root, "knowledge", "glossary.md")));
            Assert.False(File.Exists(Path.Combine(root, "evil.exe")));

            // Identical content keeps the existing file: same path, no duplicate copy.
            var duplicate = host.AddKnowledgeUploads(new[] { new BiKnowledgeUpload { Name = "glossary.md", Content = glossary } });
            Assert.Equal(new[] { "glossary.md" }, duplicate.Added);
            Assert.Single(Directory.GetFiles(Path.Combine(root, "knowledge"), "glossary*.md"));

            // Different content with the same name gets a unique suffix instead of overwriting.
            var changed = host.AddKnowledgeUploads(new[]
            {
                new BiKnowledgeUpload { Name = "glossary.md", Content = Encoding.UTF8.GetBytes("# 销售口径 v2\n") }
            });
            var renamed = Assert.Single(changed.Added);
            Assert.NotEqual("glossary.md", renamed);
            Assert.StartsWith("glossary", renamed);
            Assert.True(File.Exists(Path.Combine(root, "knowledge", renamed)));

            Assert.Contains(audit.Events, item => item.Action == "knowledge.add" &&
                                                  Assert.IsType<string>(item.Detail!["source"]) == "upload");
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public async Task Local_server_accepts_multipart_uploads_and_resumes_sse_from_last_event_id()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var completions = new ConcurrentQueue<AgentCompletion>(new[]
            {
                BiAgentTestKit.ToolCall("submit_report_plan", PlanArgs()),
                BiAgentTestKit.Final("完成。")
            });
            var host = new BiAgentHost(root, chatFactory: _ => new ScriptedChatClient(completions), configOverride: TestConfig());
            await using var handle = await BiAgentServer.StartAsync(host, 0, "test-token");
            using var http = new HttpClient { BaseAddress = new Uri(handle.Address), Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

            // Multipart upload on the same /api/knowledge/files route as the JSON path form.
            using (var form = new MultipartFormDataContent())
            {
                var file = new ByteArrayContent(Encoding.UTF8.GetBytes("# 上传文档\n\nGMV 口径。\n"));
                file.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
                form.Add(file, "files", "uploaded.md");
                var upload = await http.PostAsync("/api/knowledge/files", form);
                upload.EnsureSuccessStatusCode();
                var body = await upload.Content.ReadAsStringAsync();
                Assert.Contains("\"count\":1", body);
                Assert.Contains("uploaded.md", body);
                Assert.True(File.Exists(Path.Combine(root, "knowledge", "uploaded.md")));
            }

            var started = host.StartRun(new BiRunStartRequest { Prompt = "测试 SSE 续传" });
            await host.WaitForRunAsync(started.Id);
            var all = new List<BiEventRecord>();
            await foreach (var item in host.StreamEventsAsync(started.Id)) all.Add(item);
            Assert.True(all.Count >= 3);
            Assert.Equal("done", all[^1].Type);
            Assert.Equal(Enumerable.Range(1, all.Count).Select(index => (long)index), all.Select(item => item.Seq));

            // Resume after the first event: strictly newer events only, ending with done.
            var firstSeq = all[0].Seq;
            var resumed = new List<BiEventRecord>();
            await foreach (var item in host.StreamEventsAsync(started.Id, firstSeq)) resumed.Add(item);
            Assert.All(resumed, item => Assert.True(item.Seq > firstSeq));
            Assert.Equal(all.Skip(1).Select(item => item.Seq), resumed.Select(item => item.Seq));
            Assert.Equal("done", resumed[^1].Type);

            // Resume after the last event: only a synthetic completion is sent.
            var afterDone = new List<BiEventRecord>();
            await foreach (var item in host.StreamEventsAsync(started.Id, all[^1].Seq)) afterDone.Add(item);
            var synthetic = Assert.Single(afterDone);
            Assert.Equal("done", synthetic.Type);
            Assert.Equal(all[^1].Seq + 1, synthetic.Seq);

            // HTTP: Last-Event-ID header skips already-seen events and every event carries an id.
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/runs/{started.Id}/events");
            request.Headers.TryAddWithoutValidation("Last-Event-ID", firstSeq.ToString());
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            var streamText = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain($"id: {firstSeq}\n", streamText);
            Assert.Contains($"id: {firstSeq + 1}\n", streamText);
            Assert.Contains("event: done", streamText);
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    private sealed class MemoryRunStore : IBiRunStore
    {
        public List<BiRunRecord> Saved { get; } = new();

        public IReadOnlyList<BiRunRecord> Load() => Saved.Select(Clone).ToList();

        public void Save(BiRunRecord record)
        {
            lock (Saved)
            {
                Saved.Add(Clone(record));
                if (Saved.Count > 20) Saved.RemoveRange(0, Saved.Count - 20);
            }
        }

        private static BiRunRecord Clone(BiRunRecord record) =>
            JsonSerializer.Deserialize<BiRunRecord>(JsonSerializer.Serialize(record))!;
    }

    private sealed class MemorySessionStore : IBiSessionStore
    {
        public List<BiSession> Saved { get; } = new();

        public IReadOnlyList<BiSession> Load() => Saved.Select(Clone).ToList();

        public void Save(IReadOnlyList<BiSession> sessions)
        {
            lock (Saved)
            {
                Saved.Clear();
                Saved.AddRange(sessions.Select(Clone));
            }
        }

        private static BiSession Clone(BiSession session) =>
            JsonSerializer.Deserialize<BiSession>(JsonSerializer.Serialize(session))!;
    }

    private sealed class RecordingAuditSink : IBiAuditSink
    {
        public List<BiAuditEvent> Events { get; } = new();

        public void Record(BiAuditEvent entry)
        {
            lock (Events) Events.Add(entry);
        }
    }

    private sealed class FixedPrincipalAccessor : IBiPrincipalAccessor
    {
        public FixedPrincipalAccessor(BiPrincipal principal) => Current = principal;
        public BiPrincipal Current { get; }
    }

    private sealed class FixedToolAuthorizer : IBiToolAuthorizer
    {
        private readonly string _toolName;
        private readonly string _reason;

        public FixedToolAuthorizer(string toolName, string reason)
        {
            _toolName = toolName;
            _reason = reason;
        }

        public Task<BiToolDecision> AuthorizeAsync(BiToolAuthorizationContext context, AgentTool tool,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Equals(tool.Name, _toolName, StringComparison.OrdinalIgnoreCase)
                ? BiToolDecision.Deny(_reason)
                : BiToolDecision.Allow);
    }

    private sealed class RecordingChatClient : IChatCompletionClient
    {
        private readonly AgentCompletion _completion;

        public RecordingChatClient(AgentCompletion completion) => _completion = completion;

        public string Model => "recording-model";
        public List<AgentChatMessage> Received { get; } = new();
        public List<AgentToolSpec> ReceivedTools { get; private set; } = new();
        public string? LastSessionId { get; private set; }

        public Task<AgentCompletion> CompleteAsync(IReadOnlyList<AgentChatMessage> messages,
            IReadOnlyList<AgentToolSpec> tools, CancellationToken cancellationToken = default, string? sessionId = null)
        {
            Received.AddRange(messages);
            ReceivedTools = tools.ToList();
            LastSessionId = sessionId;
            return Task.FromResult(_completion);
        }
    }
}
