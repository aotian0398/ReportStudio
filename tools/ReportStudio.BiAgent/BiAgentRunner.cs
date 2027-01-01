using System.Diagnostics;
using System.Text.Json;
using ReportStudio.Agent;

namespace ReportStudio.BiAgent;

public sealed class BiHistoryMessage
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
}

public sealed class BiPlanDecision
{
    public bool Approved { get; set; }
    public string? Feedback { get; set; }
}

public sealed class BiAgentStep
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "ok";
    public string? Summary { get; set; }
    public string? Arguments { get; set; }
    public string? At { get; set; }
}

public sealed class BiAgentEvent
{
    /// <summary>status | step | plan | checkpoint | artifact | output | reply | error</summary>
    public string Type { get; set; } = "";
    public object? Data { get; set; }
}

public sealed class BiTurnRequest
{
    public string RunId { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string Autonomy { get; set; } = BiAutonomy.Auto;
    public List<string> Formats { get; set; } = new();
    public string OutputDir { get; set; } = "";
    public string SessionId { get; set; } = "";
    public IReadOnlyList<BiHistoryMessage> History { get; set; } = Array.Empty<BiHistoryMessage>();
    public Func<ReportPlan, CancellationToken, Task<BiPlanDecision>>? ConfirmPlan { get; set; }
    public Action<BiAgentEvent>? Emit { get; set; }
    public Action<BiAgentStep>? OnStep { get; set; }
    public Action<ReportPlan>? OnPlan { get; set; }
    public Action<BiSavedArtifact>? OnArtifact { get; set; }
    public Action<RenderedFile>? OnOutput { get; set; }
}

public sealed class BiTurnResult
{
    public string Reply { get; set; } = "";
    public ReportPlan? Plan { get; set; }
    public List<BiAgentStep> Steps { get; set; } = new();
    public List<BiSavedArtifact> Artifacts { get; set; } = new();
    public List<RenderedFile> Outputs { get; set; } = new();
    public bool Truncated { get; set; }
    public int ModelCalls { get; set; }
    public long ElapsedMs { get; set; }
}

/// <summary>
/// One agent turn for the standalone BI analyst: a plain OpenAI-compatible tool-calling loop that
/// combines the shared <see cref="AgentToolCatalog"/> tools with database exploration, knowledge
/// base and report rendering tools. A report plan must be submitted before any write/render tool
/// runs; in confirm-plan mode the run suspends at that checkpoint until the user decides.
/// </summary>
public sealed class BiAgentRunner
{
    private readonly BiWorkspace _workspace;
    private readonly ArtifactApplier _applier;
    private readonly IBiToolAuthorizer _toolAuthorizer;
    private readonly IBiAuditSink _audit;
    private readonly IBiPrincipalAccessor _principal;

    public BiAgentRunner(BiWorkspace workspace, IBiToolAuthorizer? toolAuthorizer = null,
        IBiAuditSink? audit = null, IBiPrincipalAccessor? principal = null)
    {
        _workspace = workspace;
        _applier = new ArtifactApplier(workspace);
        _toolAuthorizer = toolAuthorizer ?? AllowAllBiToolAuthorizer.Instance;
        _audit = audit ?? NullBiAuditSink.Instance;
        _principal = principal ?? LocalBiPrincipalAccessor.Instance;
    }

    private static readonly HashSet<string> GatedTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "draft_definition", "arrange_dashboard", "style_dashboard", "create_dashboard_from_image",
        "create_template_draft", "draft_report_package", "migrate_legacy_report", "migrate_report_from_image",
        "add_datasource", "render_report"
    };

    private sealed class PlanState
    {
        /// <summary>planning | awaiting | executing</summary>
        public string Phase { get; set; } = "planning";
        public bool Submitted { get; set; }
        public ReportPlan? Plan { get; set; }
    }

    private const string PlanToolDescription = """
        Submit the structured report plan for the user to review (and, in confirm-plan mode, to approve or send feedback). This MUST be called before creating or changing any datasource, metric, table, dashboard, template or report file; write and render tools are rejected until the plan is approved/recorded.
        In confirm-plan mode the tool call pauses until the user clicks confirm or sends revision feedback: on feedback, revise the plan and call submit_report_plan again with the complete updated plan; on approval, continue with execution. In auto mode it returns immediately and you continue in the same turn.
        Include the real data you discovered: the exact period, which tables/SQL you will use, each KPI with its formula, the report sections and charts, assumptions and open questions.
        """;

    private const string PlanToolSchema = """
        {"type":"object","properties":{
          "title":{"type":"string","description":"Report title, e.g. '2026年1月华东区销售分析报告'."},
          "period":{"type":"string","description":"Report period (exact dates), e.g. '2026-01-01 至 2026-01-31（数据中最新完整月）'."},
          "scope":{"type":"string","description":"Objective, audience and scope of the report."},
          "dataSources":{"type":"array","items":{"type":"string"},"description":"Database tables / SELECTs the report will use, e.g. 'sales.orders — 订单明细'."},
          "metrics":{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"definition":{"type":"string","description":"Formula / aggregation / filters."}},"required":["name","definition"]},"description":"KPIs and their definitions."},
          "sections":{"type":"array","items":{"type":"object","properties":{"title":{"type":"string"},"content":{"type":"string","description":"What the section shows and which chart/table/visual it uses."}},"required":["title"]},"description":"Report outline."},
          "assumptions":{"type":"array","items":{"type":"string"},"description":"Assumptions made (period choice, definitions, filters ...)."},
          "openQuestions":{"type":"array","items":{"type":"string"},"description":"Optional questions for the user."},
          "outputs":{"type":"array","items":{"type":"string"},"description":"Deliverable formats, e.g. ['html','docx']."}
        },"required":["title","period","scope","metrics","sections"]}
        """;

    public async Task<BiTurnResult> RunAsync(BiTurnRequest request, CancellationToken cancellationToken = default)
    {
        var chat = _workspace.Chat
                   ?? throw new InvalidOperationException("尚未配置模型：请在「设置」中填写模型 Base URL、API Key 和模型名称。");
        var watch = Stopwatch.StartNew();
        var autonomy = BiAutonomy.Normalize(request.Autonomy);
        var formats = BiConfig.NormalizeFormats(request.Formats);
        var result = new BiTurnResult();
        var planState = new PlanState();
        var steps = result.Steps;
        var artifacts = result.Artifacts;
        var outputs = result.Outputs;
        var stepIndex = 0;

        void Emit(string type, object? data) =>
            request.Emit?.Invoke(new BiAgentEvent { Type = type, Data = data });

        IReadOnlyList<AgentSkill> skills;
        try
        {
            skills = AgentSkills.Applicable(_workspace.Skills.List(), null);
        }
        catch
        {
            skills = Array.Empty<AgentSkill>();
        }

        var tools = new List<AgentTool>();
        tools.Add(new AgentTool
        {
            Name = "submit_report_plan",
            Title = "提交报告计划",
            Description = PlanToolDescription,
            ParametersJson = PlanToolSchema,
            Execute = async (args, ct) =>
            {
                var parsed = ReportPlan.Parse(args);
                if (parsed.Title.Length == 0) parsed.Title = "未命名报告";
                planState.Submitted = true;
                planState.Plan = parsed;
                result.Plan = parsed;
                request.OnPlan?.Invoke(parsed);
                Emit("plan", parsed);

                if (autonomy == BiAutonomy.ConfirmPlan)
                {
                    planState.Phase = "awaiting";
                    Emit("status", new BiStatusEvent { Status = BiRunStatus.AwaitingConfirmation });
                    Emit("checkpoint", new BiCheckpointEvent
                    {
                        Plan = parsed,
                        Message = "请确认报告计划与指标口径，确认后继续执行；也可以填写修改意见。"
                    });
                    BiPlanDecision decision;
                    if (request.ConfirmPlan is null)
                        throw new InvalidOperationException("当前运行未提供计划确认通道，无法等待用户确认。");
                    decision = await request.ConfirmPlan(parsed, ct);
                    Emit("status", new BiStatusEvent { Status = BiRunStatus.Running });
                    if (decision.Approved)
                    {
                        planState.Phase = "executing";
                        return ToolJson.Ok(new
                        {
                            approved = true,
                            planTitle = parsed.Title,
                            note = "User approved the plan. Proceed now: add datasources, create metrics/tables/dashboards/templates, verify numbers and render the report files."
                        }, "计划已确认，开始执行");
                    }
                    if (!string.IsNullOrWhiteSpace(decision.Feedback))
                    {
                        planState.Phase = "planning";
                        planState.Submitted = false;
                        planState.Plan = null;
                        return ToolJson.Ok(new
                        {
                            approved = false,
                            feedback = decision.Feedback,
                            note = "The user did not approve the plan yet. Revise the plan according to the feedback (explore more data if needed), then call submit_report_plan again with the COMPLETE revised plan."
                        }, "计划已退回修改");
                    }
                    throw new OperationCanceledException("用户取消了本次任务。");
                }

                planState.Phase = "executing";
                return ToolJson.Ok(new
                {
                    recorded = true,
                    planTitle = parsed.Title,
                    note = "Plan recorded. Continue immediately with execution: add datasources, create definitions, verify numbers, compose and render the report files."
                }, "已记录报告计划");
            }
        });
        tools.AddRange(_workspace.Catalog.Tools);
        tools.AddRange(DatabaseTools.Create(_workspace));
        tools.AddRange(KnowledgeTools.Create(_workspace));
        tools.Add(ReportTools.CreateRenderTool(_workspace, request.RunId, request.OutputDir, file =>
        {
            outputs.Add(file);
            request.OnOutput?.Invoke(file);
            Emit("output", file);
        }));

        var byName = tools.ToDictionary(tool => tool.Name, StringComparer.OrdinalIgnoreCase);
        var specs = tools.Select(tool => tool.ToSpec()).ToList();

        var messages = new List<AgentChatMessage>
        {
            AgentChatMessage.System(BiPrompt.Build(_workspace, autonomy, formats, skills))
        };
        foreach (var item in request.History)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Content)) continue;
            var role = string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user";
            messages.Add(new AgentChatMessage { Role = role, Content = item.Content.Trim() });
        }
        messages.Add(AgentChatMessage.User(request.Prompt));

        var maxSteps = Math.Clamp(_workspace.Config.MaxSteps, 1, 60);
        var maxResultChars = Math.Clamp(_workspace.Config.MaxToolResultChars, 1000, 100_000);
        var extraRounds = 0;
        var replied = false;

        for (var round = 0; round < maxSteps + extraRounds; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var completion = await chat.CompleteAsync(messages, specs, cancellationToken, request.SessionId);
            result.ModelCalls++;
            if (completion.ToolCalls.Count == 0)
            {
                result.Reply = (completion.Content ?? "").Trim();
                if (result.Reply.Length == 0) result.Reply = "模型没有返回回答，请重试。";
                replied = true;
                break;
            }

            var calls = completion.ToolCalls.Take(16).ToList();
            messages.Add(AgentChatMessage.Assistant(completion.Content, calls));
            foreach (var call in calls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tool = byName.GetValueOrDefault(call.Name);
                var step = new BiAgentStep
                {
                    Index = ++stepIndex,
                    Name = call.Name,
                    Title = tool?.Title ?? call.Name,
                    At = DateTime.Now.ToString("O")
                };
                AgentToolResult toolResult;
                JsonDocument? document = null;
                var toolStartedAt = Stopwatch.GetTimestamp();
                try
                {
                    if (tool is null)
                    {
                        toolResult = ToolJson.Error($"未知工具：{call.Name}。可用工具：{string.Join(", ", tools.Select(item => item.Name))}");
                    }
                    else
                    {
                        Exception? parseError = null;
                        try
                        {
                            document = JsonDocument.Parse(string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : call.Arguments);
                        }
                        catch (JsonException ex)
                        {
                            parseError = ex;
                        }
                        var rawArguments = document?.RootElement;
                        step.Arguments = rawArguments is { } element ? ToolJson.Preview(element) : call.Arguments;
                        if (parseError is not null)
                        {
                            toolResult = ToolJson.Error($"工具参数不是合法 JSON：{parseError.Message}");
                        }
                        else if (rawArguments is not { ValueKind: JsonValueKind.Object } argsElement)
                        {
                            toolResult = ToolJson.Error("工具参数必须是 JSON 对象。");
                        }
                        else if (GatedTools.Contains(tool.Name) && planState.Phase != "executing")
                        {
                            toolResult = ToolJson.Error(
                                planState.Submitted && autonomy == BiAutonomy.ConfirmPlan
                                    ? "报告计划尚未获得用户确认。请等待确认，或根据用户反馈修订计划并重新调用 submit_report_plan；确认后才能创建定义、数据源、模板或生成报告文件。"
                                    : "请先调用 submit_report_plan 提交报告计划，再创建数据源、定义、模板或生成报告文件。");
                        }
                        else
                        {
                            try
                            {
                                // Policy checkpoint: local mode always allows; enterprise hosts can deny by
                                // role / plan state or route write tools through an approval step.
                                var decision = await _toolAuthorizer.AuthorizeAsync(new BiToolAuthorizationContext
                                {
                                    RunId = request.RunId,
                                    SessionId = request.SessionId,
                                    Autonomy = autonomy,
                                    PlanSubmitted = planState.Submitted,
                                    PlanApproved = planState.Phase == "executing",
                                    Plan = planState.Plan
                                }, tool, cancellationToken);
                                if (!decision.Allowed)
                                {
                                    toolResult = ToolJson.Error(string.IsNullOrWhiteSpace(decision.Reason)
                                        ? "当前用户无权调用该工具：" + tool.Name
                                        : decision.Reason!);
                                }
                                else
                                {
                                    toolResult = await tool.Execute(argsElement, cancellationToken);
                                }
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                toolResult = ToolJson.Error(ex.Message);
                            }
                        }
                    }

                    var applied = toolResult.Artifacts is { Count: > 0 } || toolResult.Artifact is not null
                        ? _applier.Apply(toolResult)
                        : new List<BiSavedArtifact>();
                    foreach (var artifact in applied)
                    {
                        artifacts.Add(artifact);
                        request.OnArtifact?.Invoke(artifact);
                        Emit("artifact", artifact);
                    }
                    if (applied.Any(item => item.Action == "saved" && DefinitionNoteMirror.IsMirroredKind(item.Kind)))
                        await SyncDefinitionNotesAsync(cancellationToken);
                    var content = ArtifactApplier.AnnotateResult(toolResult.Content, applied);
                    messages.Add(AgentChatMessage.Tool(call.Id, call.Name, Clip(content, maxResultChars)));

                    step.Status = toolResult.Ok ? "ok" : "error";
                    step.Summary = toolResult.Summary ?? (toolResult.Ok ? null : FirstLine(toolResult.Content));
                }
                finally
                {
                    document?.Dispose();
                }

                AuditTool(request, call, stepIndex, toolResult, toolStartedAt);
                steps.Add(step);
                request.OnStep?.Invoke(step);
                Emit("step", step);
            }

            if (round == maxSteps - 1)
            {
                result.Truncated = true;
                messages.Add(AgentChatMessage.User(
                    "Tool-call budget exhausted. Do not call more tools. Summarize what you found or produced, the output file paths (only files actually returned by render_report), how numbers were verified, and what remains."));
                extraRounds = 1;
            }
        }

        if (!replied)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var final = await chat.CompleteAsync(messages, Array.Empty<AgentToolSpec>(), cancellationToken, request.SessionId);
            result.ModelCalls++;
            result.Reply = (final.Content ?? "").Trim();
            if (result.Reply.Length == 0) result.Reply = "已达到最大工具调用轮数，模型没有给出最终回答。";
            result.Truncated = true;
        }

        result.ElapsedMs = watch.ElapsedMilliseconds;
        Emit("reply", new BiReplyEvent
        {
            Reply = result.Reply,
            Truncated = result.Truncated,
            ModelCalls = result.ModelCalls,
            ElapsedMs = result.ElapsedMs
        });
        return result;
    }

    /// <summary>Records one tool invocation (name, status, duration); arguments stay out of the audit log.</summary>
    private void AuditTool(BiTurnRequest request, AgentToolCall call, int stepIndex, AgentToolResult result,
        long startedAt)
    {
        try
        {
            var principal = _principal.Current;
            _audit.Record(new BiAuditEvent
            {
                Action = "tool.call",
                ActorId = principal.Id,
                ActorName = principal.Name,
                TenantId = principal.TenantId,
                TargetType = "tool",
                TargetId = call.Name,
                Outcome = result.Ok ? "ok" : "error",
                Detail = new Dictionary<string, object?>
                {
                    ["runId"] = request.RunId,
                    ["sessionId"] = request.SessionId,
                    ["step"] = stepIndex,
                    ["durationMs"] = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds
                }
            });
        }
        catch
        {
            // Audit failures never abort a run.
        }
    }

    /// <summary>
    /// Indexes freshly mirrored definition notes so a kb_search later in the same run can find them.
    /// Indexing failures are surfaced through KnowledgeStatus and never abort the run.
    /// </summary>
    private async Task SyncDefinitionNotesAsync(CancellationToken cancellationToken)
    {
        try
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                if (await _workspace.Knowledge.SyncAsync(false, cancellationToken)) return;
                await Task.Delay(300, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Best effort: the next knowledge sync picks the mirrors up.
        }
    }

    private static string Clip(string text, int max) =>
        string.IsNullOrEmpty(text) || text.Length <= max ? text : text[..max] + "\n… (truncated)";

    private static string? FirstLine(string text)
    {
        var line = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return line.Length == 0 ? null : (line.Length <= 160 ? line : line[..160] + "…");
    }
}
