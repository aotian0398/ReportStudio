using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ReportStudio.Agent;
using ReportStudio.BiAgent;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>Standalone BI agent runtime: plan gate, auto/confirm modes, host persistence and local API.</summary>
public class BiAgentRuntimeTests
{
    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static BiConfig TestConfig(string autonomy = BiAutonomy.Auto) => new()
    {
        Model = "fake-model",
        BaseUrl = "http://127.0.0.1:9/v1",
        ApiKey = "test-key",
        Autonomy = autonomy,
        Formats = new List<string> { "html", "docx" },
        MaxSteps = 30,
        MaxToolResultChars = 20_000,
        TimeoutSeconds = 30
    };

    private static string PlanArgs(string title) => Json(new
    {
        title,
        period = "2026-01-01 至 2026-01-31（数据中最新完整月）",
        scope = "分析 2026 年 1 月各区域销售表现，面向管理层。",
        dataSources = new[] { "orders — 订单明细" },
        metrics = new[] { new { name = "总金额", definition = "SUM(amount)" } },
        sections = new[] { new { title = "概览", content = "KPI 卡片与区域销售柱状图" } },
        assumptions = new[] { "金额单位为元，不含退款" },
        outputs = new[] { "html", "docx" }
    });

    private static string MetricArgs(string id, string name, string extra = "") =>
        "{\"kind\":\"metric\",\"definition\":{\"id\":\"" + id + "\",\"name\":\"" + name +
        "\",\"project\":\"默认项目\",\"sourceId\":\"ds_orders\",\"agg\":\"sum\",\"field\":\"amount\"" + extra + "}}";

    private static string DashboardArgs() => Json(new
    {
        kind = "dashboard",
        definition = new
        {
            id = "dash_sales",
            name = "销售看板",
            project = "默认项目",
            width = 1280,
            height = 720,
            canvases = new[]
            {
                new
                {
                    id = "main",
                    name = "总览",
                    isStart = true,
                    cards = new object[]
                    {
                        new { id = "kpi_total", type = "metric", title = "总金额", x = 24, y = 24, w = 280, h = 140, metricId = "m_total", format = "#,##0" },
                        new { id = "chart_region", type = "chart", title = "区域销售", x = 24, y = 180, w = 560, h = 320, chartType = "bar", metricId = "m_by_region" },
                        new { id = "note", type = "text", title = "洞察", text = "华东区域贡献最高。", x = 620, y = 180, w = 400, h = 120 }
                    }
                }
            }
        }
    });

    private static string TemplateArgs() => Json(new
    {
        title = "销售分析报告",
        format = "docx",
        style = "business",
        content = "# 销售分析报告\n\n## 概览\n\n本期总金额 {{m:m_total|#,##0}} 元。\n\n{{chart:bar|m_by_region|区域销售}}\n"
    });

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(25);
        }
        Assert.True(condition(), "等待条件超时");
    }

    [Fact]
    public async Task Auto_mode_runs_plan_exploration_modeling_and_renders_html_and_docx()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            BiAgentTestKit.CreateSalesDatabase(root);
            BiAgentTestKit.WriteKnowledge(root, "glossary.md", "# 销售口径\n\nGMV 指订单金额之和，不含退款。\n");
            var client = new ScriptedChatClient(new[]
            {
                BiAgentTestKit.ToolCall("kb_search", Json(new { query = "销售口径" })),
                BiAgentTestKit.ToolCall("db_describe_table", Json(new { connection = "sales", table = "orders" })),
                BiAgentTestKit.ToolCall("submit_report_plan", PlanArgs("2026年1月销售分析报告")),
                BiAgentTestKit.ToolCall("add_datasource", Json(new { connection = "sales", table = "orders", id = "ds_orders", name = "订单明细" })),
                BiAgentTestKit.ToolCall("draft_definition", MetricArgs("m_total", "总金额", ",\"format\":\"#,##0\"")),
                BiAgentTestKit.ToolCall("draft_definition", MetricArgs("m_by_region", "区域金额", ",\"groupBy\":\"region\"")),
                BiAgentTestKit.ToolCall("draft_definition", DashboardArgs()),
                BiAgentTestKit.ToolCall("create_template_draft", TemplateArgs()),
                BiAgentTestKit.ToolCall("render_report", Json(new { kind = "template", id = "销售分析报告", formats = new[] { "docx" } })),
                BiAgentTestKit.ToolCall("render_report", Json(new { kind = "dashboard", id = "dash_sales", formats = new[] { "html" } })),
                BiAgentTestKit.Final("已完成 2026 年 1 月销售分析报告：输出文件为 report.docx 与 report.html，核心指标总金额为 301 元。")
            });
            var host = new BiAgentHost(root, chatFactory: _ => client, configOverride: TestConfig());
            host.SaveConnection(new BiConnectionInput { Id = "sales", Name = "销售库", Type = "sqlite", FilePath = Path.Combine(root, "samples", "sales.db") });
            await host.SyncKnowledgeAsync();

            var events = new List<string>();
            var record = await host.RunAndWaitAsync(
                new BiRunStartRequest { Prompt = "出个 2026年1月销售分析报告" },
                null,
                item => { lock (events) events.Add(item.Type); });

            Assert.Equal(BiRunStatus.Succeeded, record.Status);
            Assert.Null(record.Error);
            Assert.Equal("2026年1月销售分析报告", record.Plan?.Title);
            Assert.Equal("SUM(amount)", record.Plan?.Metrics.Single().Detail);
            Assert.Equal(10, record.Steps.Count);
            Assert.All(record.Steps, step => Assert.Equal("ok", step.Status));
            Assert.Equal("kb_search", record.Steps[0].Name);
            Assert.All(record.Steps, step => Assert.NotNull(step.Summary));
            Assert.Equal(11, record.ModelCalls);
            Assert.False(record.Truncated);

            Assert.Equal(4, record.Artifacts.Count);
            Assert.All(record.Artifacts, artifact => Assert.Equal("saved", artifact.Action));
            Assert.Contains(record.Artifacts, artifact => artifact.Kind == "metric" && artifact.Id == "m_total");
            Assert.Contains(record.Artifacts, artifact => artifact.Kind == "metric" && artifact.Id == "m_by_region");
            Assert.Contains(record.Artifacts, artifact => artifact.Kind == "dashboard" && artifact.Id == "dash_sales");
            Assert.Contains(record.Artifacts, artifact => artifact.Kind == "template" && artifact.Name == "销售分析报告");

            Assert.Equal(2, record.Outputs.Count);
            var docx = Assert.Single(record.Outputs, file => file.Format == "docx");
            var html = Assert.Single(record.Outputs, file => file.Format == "html");
            Assert.Equal("report.docx", docx.Name);
            Assert.Equal("report.html", html.Name);
            Assert.True(File.Exists(docx.AbsolutePath));
            Assert.True(File.Exists(html.AbsolutePath));
            Assert.Contains(root, docx.AbsolutePath);
            var htmlText = File.ReadAllText(html.AbsolutePath);
            Assert.Contains("301", htmlText);
            Assert.Contains("<svg", htmlText);
            var header = new byte[2];
            using (var stream = File.OpenRead(docx.AbsolutePath)) stream.ReadExactly(header);
            Assert.Equal(new byte[] { 0x50, 0x4B }, header);

            Assert.Contains("plan", events);
            Assert.Contains("artifact", events);
            Assert.Contains("output", events);
            Assert.Contains("reply", events);
            Assert.Equal("done", events[^1]);

            // Saved definitions are reusable in the workspace.
            var workspace = host.Workspace;
            Assert.Contains(workspace.Store.Metrics, metric => metric.Id == "m_total");
            Assert.Contains(workspace.Store.Metrics, metric => metric.Id == "m_by_region");
            Assert.Contains(workspace.Store.Dashboards, item => item.Id == "dash_sales");
            Assert.Contains(workspace.Store.Templates, item => item.Name == "销售分析报告");
            Assert.Equal("output/" + record.Id, record.OutputDir);
            Assert.True(File.Exists(Path.Combine(root, "state", "runs", record.Id + ".json")));

            // The model saw the recorded plan before any write tool, and auto-saved ids after drafts.
            var callAfterPlan = client.Received[3];
            Assert.Contains(callAfterPlan, message =>
                message.Role == "tool" && message.Name == "submit_report_plan" && message.Content.Contains("recorded"));
            var callAfterMetricDraft = client.Received[5];
            Assert.Contains(callAfterMetricDraft, message =>
                message.Role == "tool" && message.Content.Contains("savedToWorkspace") && message.Content.Contains("m_total"));

            // Session history recorded the user prompt and the final reply.
            var session = host.GetSession(record.SessionId);
            Assert.NotNull(session);
            Assert.Equal(2, session!.Messages.Count);
            Assert.Contains("2026年1月销售分析报告", session.Messages[0].Content);
            Assert.Contains("report.html", session.Messages[1].Content);
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public async Task Confirm_plan_mode_pauses_for_feedback_approval_and_supports_cancel()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var client = new ScriptedChatClient(new[]
            {
                BiAgentTestKit.ToolCall("submit_report_plan", PlanArgs("销售分析报告（初稿）")),
                BiAgentTestKit.ToolCall("submit_report_plan", PlanArgs("销售分析报告（按渠道拆分）")),
                BiAgentTestKit.Final("已按确认后的计划完成。")
            });
            var host = new BiAgentHost(root, chatFactory: _ => client, configOverride: TestConfig(BiAutonomy.ConfirmPlan));
            var started = host.StartRun(new BiRunStartRequest { Prompt = "出个 2026年1月销售分析报告" });

            await WaitUntilAsync(() =>
            {
                var run = host.GetRun(started.Id);
                return run.Status == BiRunStatus.AwaitingConfirmation && run.Plan?.Title == "销售分析报告（初稿）";
            });
            var awaiting = host.GetRun(started.Id);
            Assert.Empty(awaiting.Steps);
            Assert.Empty(awaiting.Artifacts);
            Assert.Equal(1, client.Received.Count);

            // Feedback sends the run back to planning; the model must submit a revised plan.
            Assert.True(host.ConfirmPlan(started.Id, false, "请按渠道拆分并补充渠道占比"));
            await WaitUntilAsync(() =>
            {
                var run = host.GetRun(started.Id);
                return run.Status == BiRunStatus.AwaitingConfirmation && run.Plan?.Title == "销售分析报告（按渠道拆分）";
            });
            Assert.Equal(2, client.Received.Count);
            Assert.Contains(client.Received[1], message =>
                message.Role == "tool" && message.Name == "submit_report_plan" && message.Content.Contains("请按渠道拆分并补充渠道占比"));
            Assert.Contains(client.Received[1], message =>
                message.Role == "tool" && message.Name == "submit_report_plan" && message.Content.Contains("\"approved\":false"));

            Assert.True(host.ConfirmPlan(started.Id, true, null));
            await WaitUntilAsync(() => host.GetRun(started.Id).Status == BiRunStatus.Succeeded);
            var finished = host.GetRun(started.Id);
            Assert.Equal("已按确认后的计划完成。", finished.Reply);
            Assert.Equal("请按渠道拆分并补充渠道占比", finished.PlanFeedback);
            Assert.Equal("销售分析报告（按渠道拆分）", finished.Plan?.Title);
            Assert.Equal(2, finished.Steps.Count);
            Assert.Empty(finished.Artifacts);
            Assert.Contains(client.Received[2], message =>
                message.Role == "tool" && message.Content.Contains("\"approved\":true"));

            // Cancelling while waiting for confirmation ends the run as cancelled.
            var cancelClient = new ScriptedChatClient(new[]
            {
                BiAgentTestKit.ToolCall("submit_report_plan", PlanArgs("待取消的报告"))
            });
            var cancelHost = new BiAgentHost(BiAgentTestKit.NewWorkspace(), chatFactory: _ => cancelClient,
                configOverride: TestConfig(BiAutonomy.ConfirmPlan));
            try
            {
                var pending = cancelHost.StartRun(new BiRunStartRequest { Prompt = "出个报告" });
                await WaitUntilAsync(() => cancelHost.GetRun(pending.Id).Status == BiRunStatus.AwaitingConfirmation);
                Assert.True(cancelHost.CancelRun(pending.Id));
                await WaitUntilAsync(() => cancelHost.GetRun(pending.Id).Status == BiRunStatus.Cancelled);
            }
            finally
            {
                BiAgentTestKit.TryDelete(cancelHost.Root);
            }
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public async Task Write_tools_are_rejected_until_a_plan_is_submitted()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var client = new ScriptedChatClient(new[]
            {
                BiAgentTestKit.ToolCall("draft_definition", MetricArgs("m_gate", "过早的度量")),
                BiAgentTestKit.ToolCall("submit_report_plan", PlanArgs("计划先行")),
                BiAgentTestKit.ToolCall("draft_definition", MetricArgs("m_gate", "过早的度量")),
                BiAgentTestKit.Final("完成。")
            });
            var host = new BiAgentHost(root, chatFactory: _ => client, configOverride: TestConfig());
            var record = await host.RunAndWaitAsync(new BiRunStartRequest { Prompt = "出个报告" }, null);

            Assert.Equal(BiRunStatus.Succeeded, record.Status);
            Assert.Equal(3, record.Steps.Count);
            Assert.Equal("error", record.Steps[0].Status);
            Assert.Contains("submit_report_plan", record.Steps[0].Summary);
            Assert.Equal("ok", record.Steps[1].Status);
            Assert.Equal("ok", record.Steps[2].Status);
            var saved = Assert.Single(record.Artifacts);
            Assert.Equal("m_gate", saved.Id);
            Assert.Contains(client.Received[1], message =>
                message.Role == "tool" && message.Content.Contains("请先调用 submit_report_plan"));
            Assert.Contains(client.Received[3], message =>
                message.Role == "tool" && message.Content.Contains("savedToWorkspace"));
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public async Task End_to_end_uses_openai_compatible_chat_and_embedding_http_endpoints()
    {
        var root = BiAgentTestKit.NewWorkspace();
        WebApplication? fake = null;
        try
        {
            BiAgentTestKit.CreateSalesDatabase(root);
            BiAgentTestKit.WriteKnowledge(root, "glossary.md", "# 销售口径\n\nGMV 指订单金额之和，不含退款。\n");
            var chatResponses = new ConcurrentQueue<AgentCompletion>(new[]
            {
                BiAgentTestKit.ToolCall("kb_search", Json(new { query = "销售口径" })),
                BiAgentTestKit.ToolCall("submit_report_plan", PlanArgs("HTTP 端到端销售报告")),
                BiAgentTestKit.ToolCall("add_datasource", Json(new { connection = "sales", table = "orders", id = "ds_orders", name = "订单明细" })),
                BiAgentTestKit.ToolCall("draft_definition", MetricArgs("m_total", "总金额", ",\"format\":\"#,##0\"")),
                BiAgentTestKit.ToolCall("create_template_draft", Json(new
                {
                    title = "HTTP 销售报告",
                    format = "docx",
                    content = "# 销售分析报告\n\n本期总金额 {{m:m_total|#,##0}} 元。\n"
                })),
                BiAgentTestKit.ToolCall("render_report", Json(new { kind = "template", id = "HTTP 销售报告", formats = new[] { "docx" } })),
                BiAgentTestKit.Final("HTTP 端到端完成，已生成 report.docx。")
            });
            var authHeaders = new ConcurrentBag<string>();
            var embeddingModels = new ConcurrentBag<string>();

            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            fake = builder.Build();
            fake.MapPost("/v1/chat/completions", async (HttpContext context) =>
            {
                authHeaders.Add(context.Request.Headers.Authorization.ToString());
                using var body = await JsonDocument.ParseAsync(context.Request.Body);
                var hasTools = body.RootElement.TryGetProperty("tools", out var tools) && tools.GetArrayLength() > 0;
                if (!hasTools || !chatResponses.TryDequeue(out var completion))
                {
                    context.Response.StatusCode = 400;
                    await context.Response.WriteAsync("{\"error\":{\"message\":\"no scripted response\"}}");
                    return;
                }
                var payload = JsonSerializer.Serialize(new
                {
                    choices = new[]
                    {
                        new
                        {
                            message = new
                            {
                                role = "assistant",
                                content = completion.Content,
                                tool_calls = completion.ToolCalls.Count == 0
                                    ? null
                                    : completion.ToolCalls.Select(call => new
                                    {
                                        id = call.Id,
                                        type = "function",
                                        function = new { name = call.Name, arguments = call.Arguments }
                                    }).ToArray()
                            },
                            finish_reason = completion.ToolCalls.Count > 0 ? "tool_calls" : "stop"
                        }
                    }
                });
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(payload);
            });
            fake.MapPost("/v1/embeddings", async (HttpContext context) =>
            {
                using var body = await JsonDocument.ParseAsync(context.Request.Body);
                embeddingModels.Add(body.RootElement.GetProperty("model").GetString() ?? "");
                var inputs = body.RootElement.GetProperty("input").EnumerateArray()
                    .Select(item => item.GetString() ?? "").ToList();
                var payload = JsonSerializer.Serialize(new
                {
                    data = inputs.Select((text, index) => new
                    {
                        index,
                        embedding = FakeEmbeddingClient.Vector(text)
                    })
                });
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(payload);
            });
            await fake.StartAsync();
            var address = fake.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!
                .Addresses.First();
            var baseUrl = new Uri(new Uri(address), "/v1").ToString().TrimEnd('/');

            var config = new BiConfig
            {
                Model = "fake-model",
                BaseUrl = baseUrl,
                ApiKey = "sk-http-test",
                EmbeddingModel = "fake-embed",
                Autonomy = BiAutonomy.Auto,
                Formats = new List<string> { "html", "docx" },
                MaxSteps = 20,
                TimeoutSeconds = 30
            };
            var host = new BiAgentHost(root, configOverride: config);
            host.SaveConnection(new BiConnectionInput { Id = "sales", Name = "销售库", Type = "sqlite", FilePath = Path.Combine(root, "samples", "sales.db") });
            await host.SyncKnowledgeAsync();
            var knowledge = host.GetKnowledge();
            Assert.True(knowledge.Status.EmbeddingConfigured);
            Assert.True(knowledge.Status.EmbeddedChunks > 0);
            Assert.Contains("fake-embed", embeddingModels);
            var semantic = await host.Workspace.Knowledge.SearchAsync("收入怎么计算", 5, "semantic");
            Assert.True(semantic.EmbeddingUsed);
            Assert.Equal("glossary.md", semantic.Hits[0].Path);

            var record = await host.RunAndWaitAsync(new BiRunStartRequest { Prompt = "出个销售分析报告" }, null);
            Assert.Equal(BiRunStatus.Succeeded, record.Status);
            Assert.Equal("HTTP 端到端完成，已生成 report.docx。", record.Reply);
            var docx = Assert.Single(record.Outputs);
            Assert.Equal("docx", docx.Format);
            Assert.True(File.Exists(docx.AbsolutePath));
            Assert.Contains(record.Artifacts, artifact => artifact.Kind == "metric" && artifact.Id == "m_total");
            Assert.Contains(record.Artifacts, artifact => artifact.Kind == "template" && artifact.Name == "HTTP 销售报告");
            Assert.Contains(authHeaders, header => header == "Bearer sk-http-test");
            Assert.Empty(chatResponses);
            Assert.Contains(embeddingModels, model => model == "fake-embed");
        }
        finally
        {
            if (fake is not null)
            {
                await fake.StopAsync();
                await fake.DisposeAsync();
            }
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public async Task Cli_init_db_knowledge_and_tools_commands_work_headlessly()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var dbPath = BiAgentTestKit.CreateSalesDatabase(root);

            async Task<(int Exit, string Out, string Err)> Run(params string[] args)
            {
                var output = new StringWriter();
                var error = new StringWriter();
                var exit = await BiCli.RunAsync(args, output, error, TextReader.Null);
                return (exit, output.ToString(), error.ToString());
            }

            var init = await Run("init", "--dir", root);
            Assert.Equal(0, init.Exit);
            Assert.True(File.Exists(Path.Combine(root, "biagent.json")));
            Assert.True(Directory.Exists(Path.Combine(root, "knowledge")));

            var addDb = await Run("db", "add", "sales", "--type", "sqlite", "--file-path", dbPath, "--dir", root);
            Assert.Equal(0, addDb.Exit);
            Assert.Contains("已保存数据库连接：sales", addDb.Out);
            Assert.Contains("连接测试：连接成功", addDb.Out);

            var listDb = await Run("db", "list", "--dir", root);
            Assert.Equal(0, listDb.Exit);
            Assert.Contains("sales", listDb.Out);

            var badDb = await Run("db", "add", "bad", "--type", "nope", "--dir", root);
            Assert.NotEqual(0, badDb.Exit);

            BiAgentTestKit.WriteKnowledge(root, "glossary.md", "# 销售口径\n\nGMV 指订单金额之和。\n");
            var reindex = await Run("knowledge", "reindex", "--dir", root);
            Assert.Equal(0, reindex.Exit);
            Assert.Contains("1 篇文档", reindex.Out);
            Assert.Contains("glossary.md", reindex.Out);

            var tools = await Run("tools", "--dir", root);
            Assert.Equal(0, tools.Exit);
            Assert.Contains("db_query", tools.Out);
            Assert.Contains("kb_search", tools.Out);
            Assert.Contains("render_report", tools.Out);
            Assert.Contains("submit_report_plan", tools.Out);

            var askWithoutModel = await Run("ask", "出个报告", "--dir", root, "--model", "");
            Assert.Equal(2, askWithoutModel.Exit);
            Assert.Contains("尚未配置模型", askWithoutModel.Err);

            var unknown = await Run("frobnicate", "--dir", root);
            Assert.Equal(2, unknown.Exit);
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public async Task Local_server_exposes_settings_connections_knowledge_runs_and_sse()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var dbPath = BiAgentTestKit.CreateSalesDatabase(root);
            var glossaryPath = BiAgentTestKit.WriteKnowledge(root, "glossary.md", "# 销售口径\n\nGMV 指订单金额之和。\n");
            var completions = new ConcurrentQueue<AgentCompletion>(new[]
            {
                BiAgentTestKit.ToolCall("submit_report_plan", PlanArgs("接口测试报告")),
                BiAgentTestKit.Final("完成：report.html")
            });
            var host = new BiAgentHost(root, chatFactory: _ => new ScriptedChatClient(completions), configOverride: TestConfig());
            await using var handle = await BiAgentServer.StartAsync(host, 0, "test-token", devCors: true);
            Assert.True(handle.Port > 0);

            using var http = new HttpClient { BaseAddress = new Uri(handle.Address), Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

            // Token is required for every /api request.
            using (var anonymous = new HttpClient { BaseAddress = new Uri(handle.Address) })
            {
                var denied = await anonymous.GetAsync("/api/health");
                Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            }

            var health = await http.GetStringAsync("/api/health");
            Assert.Contains("ReportStudio BI Agent", health);

            // Settings: the API key is write-only.
            var settingsResponse = await http.PutAsJsonAsync("/api/settings", new
            {
                model = "fake-model",
                baseUrl = "http://127.0.0.1:9/v1",
                apiKey = "sk-super-secret-value",
                autonomy = "auto",
                formats = new[] { "html", "docx" },
                maxSteps = 20
            });
            settingsResponse.EnsureSuccessStatusCode();
            var settingsBody = await settingsResponse.Content.ReadAsStringAsync();
            Assert.Contains("\"configured\":true", settingsBody);
            Assert.Contains("\"apiKeyConfigured\":true", settingsBody);
            Assert.DoesNotContain("sk-super-secret-value", settingsBody);

            // Connections: create, list (credentials never returned), test.
            var createConnection = await http.PostAsJsonAsync("/api/connections", new
            {
                id = "sales", name = "销售库", type = "sqlite", filePath = dbPath
            });
            createConnection.EnsureSuccessStatusCode();
            var connections = await http.GetStringAsync("/api/connections");
            Assert.Contains("\"id\":\"sales\"", connections);
            Assert.DoesNotContain("connectionString", connections);
            var testConnection = await http.PostAsJsonAsync("/api/connections/test", new { id = "sales" });
            Assert.Contains("\"ok\":true", await testConnection.Content.ReadAsStringAsync());

            // Knowledge: add a document and wait for the background index.
            var addKnowledge = await http.PostAsJsonAsync("/api/knowledge/files", new { paths = new[] { glossaryPath } });
            addKnowledge.EnsureSuccessStatusCode();
            await WaitUntilAsync(() =>
            {
                var body = http.GetStringAsync("/api/knowledge").GetAwaiter().GetResult();
                return body.Contains("glossary.md") && body.Contains("\"indexing\":false") && body.Contains("\"totalChunks\":1");
            });

            // Run + SSE stream.
            var runResponse = await http.PostAsJsonAsync("/api/runs", new { prompt = "出个接口测试报告" });
            runResponse.EnsureSuccessStatusCode();
            string runId;
            using (var document = JsonDocument.Parse(await runResponse.Content.ReadAsStringAsync()))
                runId = document.RootElement.GetProperty("id").GetString()!;

            var sseText = new StringBuilder();
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            using (var streamResponse = await http.GetAsync($"/api/runs/{runId}/events",
                       HttpCompletionOption.ResponseHeadersRead, timeout.Token))
            {
                streamResponse.EnsureSuccessStatusCode();
                Assert.Equal("text/event-stream", streamResponse.Content.Headers.ContentType?.MediaType);
                await using var stream = await streamResponse.Content.ReadAsStreamAsync(timeout.Token);
                using var reader = new StreamReader(stream);
                while (true)
                {
                    var line = await reader.ReadLineAsync(timeout.Token);
                    if (line is null) break;
                    sseText.AppendLine(line);
                }
            }
            var sse = sseText.ToString();
            Assert.Contains("event: plan", sse);
            Assert.Contains("event: step", sse);
            Assert.Contains("event: reply", sse);
            Assert.Contains("event: done", sse);

            var runBody = await http.GetStringAsync($"/api/runs/{runId}");
            Assert.Contains("\"status\":\"succeeded\"", runBody);
            Assert.Contains("完成：report.html", runBody);
            var runs = await http.GetStringAsync("/api/runs");
            Assert.Contains(runId, runs);
            var sessions = await http.GetStringAsync("/api/sessions");
            Assert.Contains("出个接口测试报告", sessions);
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }
}
