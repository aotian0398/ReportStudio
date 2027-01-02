using System.Diagnostics;
using System.Text.Json;
using ReportStudio.Agent;

namespace ReportStudio.BiAgent;

/// <summary>Payload of a "reply" event; serialized camelCase.</summary>
public sealed record BiReplyPayload(string Reply, bool Truncated, int ModelCalls, long ElapsedMs);

/// <summary>Host supplies the chat client, prompt, tools, artifact persistence and policy hooks.</summary>
public sealed class BiAgentTurnHost
{
    public required IChatCompletionClient Chat { get; init; }
    public required string SystemPrompt { get; init; }
    /// <summary>Host-specific tools (catalog / database / knowledge / render); the plan tool is added by the engine.</summary>
    public required Func<BiAgentPlanFlow, IReadOnlyList<AgentTool>> CreateTools { get; init; }
    /// <summary>Persists draft artifacts returned by tools and reports what happened (empty = nothing to save).</summary>
    public required Func<AgentToolResult, IReadOnlyList<BiSavedArtifact>> ApplyArtifacts { get; init; }
    /// <summary>Annotates the tool result content sent back to the model with the saved-artifact summary.</summary>
    public Func<AgentToolResult, IReadOnlyList<BiSavedArtifact>, string> AnnotateResult { get; init; } =
        (result, _) => result.Content;
    /// <summary>Runs after artifacts were applied (for example re-indexing definition mirrors).</summary>
    public Func<IReadOnlyList<BiSavedArtifact>, CancellationToken, Task>? AfterArtifactsAsync { get; init; }
    public IBiToolAuthorizer ToolAuthorizer { get; init; } = AllowAllBiToolAuthorizer.Instance;
    public IBiAuditSink Audit { get; init; } = NullBiAuditSink.Instance;
    public IBiPrincipalAccessor Principal { get; init; } = LocalBiPrincipalAccessor.Instance;
    public IReadOnlySet<string>? GatedTools { get; init; }
}

/// <summary>
/// The single tool-calling loop shared by the desktop sidecar (local workspace) and the enterprise
/// server (tenant stores): plan gate, tool authorization, artifact persistence, step tracing and
/// final-answer handling. Hosts only supply tools, prompt and persistence callbacks.
/// </summary>
public static class BiAgentTurnEngine
{
    public static readonly IReadOnlySet<string> DefaultGatedTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "draft_definition", "arrange_dashboard", "style_dashboard", "create_dashboard_from_image",
        "create_template_draft", "draft_report_package", "migrate_legacy_report", "migrate_report_from_image",
        "add_datasource", "render_report"
    };

    public static async Task<BiAgentTurnOutcome> RunAsync(BiAgentTurnHost host, BiAgentTurnOptions options,
        CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var autonomy = BiAutonomy.Normalize(options.Autonomy);
        var maxSteps = Math.Clamp(options.MaxSteps, 1, 60);
        var maxResultChars = Math.Clamp(options.MaxToolResultChars, 1000, 100_000);
        var gated = host.GatedTools ?? DefaultGatedTools;
        var outcome = new BiAgentTurnOutcome();
        var steps = outcome.Steps;
        var artifacts = outcome.Artifacts;
        var stepIndex = 0;

        void Emit(string type, object? data) => options.Emit?.Invoke(type, data);

        var flow = new BiAgentPlanFlow
        {
            Autonomy = autonomy,
            ConfirmPlan = options.ConfirmPlan,
            Emit = Emit,
            OnPlan = plan =>
            {
                outcome.Plan = plan;
                options.OnPlan?.Invoke(plan);
            }
        };
        options.ConfigurePlan?.Invoke(flow);
        var tools = new List<AgentTool> { flow.CreateTool() };
        tools.AddRange(host.CreateTools(flow));
        var byName = tools.ToDictionary(tool => tool.Name, StringComparer.OrdinalIgnoreCase);
        var specs = tools.Select(tool => tool.ToSpec()).ToList();

        var messages = new List<AgentChatMessage> { AgentChatMessage.System(host.SystemPrompt) };
        foreach (var item in options.History)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Content)) continue;
            var role = string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user";
            messages.Add(new AgentChatMessage { Role = role, Content = item.Content.Trim() });
        }
        messages.Add(AgentChatMessage.User(options.Prompt));

        var planState = flow.State;
        var extraRounds = 0;
        var replied = false;

        for (var round = 0; round < maxSteps + extraRounds; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var completion = await host.Chat.CompleteAsync(messages, specs, cancellationToken, options.SessionId);
            outcome.ModelCalls++;
            AddUsage(outcome, completion.Usage);
            if (options.MaxTotalTokens > 0 && outcome.TotalTokens >= options.MaxTotalTokens)
            {
                outcome.Truncated = true;
                outcome.TokenBudgetExceeded = true;
                outcome.Reply = $"已达到单次运行的令牌预算上限（{options.MaxTotalTokens} tokens），任务已停止；请缩小分析范围或联系管理员调整限额。";
                replied = true;
                break;
            }
            if (completion.ToolCalls.Count == 0)
            {
                outcome.Reply = (completion.Content ?? "").Trim();
                if (outcome.Reply.Length == 0) outcome.Reply = "模型没有返回回答，请重试。";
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
                        else if (gated.Contains(tool.Name) && planState.Phase != "executing")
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
                                var decision = await host.ToolAuthorizer.AuthorizeAsync(new BiToolAuthorizationContext
                                {
                                    RunId = options.RunId,
                                    SessionId = options.SessionId,
                                    Autonomy = autonomy,
                                    PlanSubmitted = planState.Submitted,
                                    PlanApproved = planState.Phase == "executing",
                                    Plan = planState.Plan
                                }, tool, cancellationToken);
                                if (decision.RequiresApproval)
                                {
                                    if (options.RequestToolApproval is null)
                                    {
                                        toolResult = ToolJson.Error(string.IsNullOrWhiteSpace(decision.Reason)
                                            ? "该工具需要人工审批，但当前运行不支持审批。"
                                            : decision.Reason!);
                                    }
                                    else
                                    {
                                        var approval = await options.RequestToolApproval(new BiToolApprovalRequest
                                        {
                                            RunId = options.RunId,
                                            SessionId = options.SessionId,
                                            ToolName = tool.Name,
                                            ToolTitle = tool.Title,
                                            ArgumentsJson = rawArguments.Value.GetRawText(),
                                            Reason = decision.Reason ?? ""
                                        }, cancellationToken);
                                        if (approval.Approved)
                                        {
                                            toolResult = await tool.Execute(argsElement, cancellationToken);
                                        }
                                        else
                                        {
                                            toolResult = ToolJson.Error(string.IsNullOrWhiteSpace(approval.Feedback)
                                                ? $"用户拒绝了工具「{tool.Name}」的调用，请调整方案后继续。"
                                                : $"用户拒绝了工具「{tool.Name}」的调用：{approval.Feedback}");
                                        }
                                    }
                                }
                                else if (!decision.Allowed)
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
                            catch (BiAgentAwaitingConfirmationException)
                            {
                                throw;
                            }
                            catch (BiAgentToolApprovalPendingException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                toolResult = ToolJson.Error(ex.Message);
                            }
                        }
                    }

                    var applied = host.ApplyArtifacts(toolResult);
                    foreach (var artifact in applied)
                    {
                        artifacts.Add(artifact);
                        options.OnArtifact?.Invoke(artifact);
                        Emit("artifact", artifact);
                    }
                    if (host.AfterArtifactsAsync is not null && applied.Count > 0)
                        await host.AfterArtifactsAsync(applied, cancellationToken);
                    var content = host.AnnotateResult(toolResult, applied);
                    messages.Add(AgentChatMessage.Tool(call.Id, call.Name, Clip(content, maxResultChars)));

                    step.Status = toolResult.Ok ? "ok" : "error";
                    step.Summary = toolResult.Summary ?? (toolResult.Ok ? null : FirstLine(toolResult.Content));
                }
                finally
                {
                    document?.Dispose();
                }

                AuditTool(host, options, call, stepIndex, toolResult, toolStartedAt);
                steps.Add(step);
                options.OnStep?.Invoke(step);
                Emit("step", step);
            }

            if (round == maxSteps - 1)
            {
                outcome.Truncated = true;
                messages.Add(AgentChatMessage.User(
                    "Tool-call budget exhausted. Do not call more tools. Summarize what you found or produced, the output file paths (only files actually returned by render_report), how numbers were verified, and what remains."));
                extraRounds = 1;
            }
        }

        if (!replied)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var final = await host.Chat.CompleteAsync(messages, Array.Empty<AgentToolSpec>(), cancellationToken, options.SessionId);
            outcome.ModelCalls++;
            AddUsage(outcome, final.Usage);
            outcome.Reply = (final.Content ?? "").Trim();
            if (outcome.Reply.Length == 0) outcome.Reply = "已达到最大工具调用轮数，模型没有给出最终回答。";
            outcome.Truncated = true;
        }

        outcome.ElapsedMs = watch.ElapsedMilliseconds;
        Emit("reply", new BiReplyPayload(outcome.Reply, outcome.Truncated, outcome.ModelCalls, outcome.ElapsedMs));
        return outcome;
    }

    private static void AddUsage(BiAgentTurnOutcome outcome, AgentUsage? usage)
    {
        if (usage is null) return;
        var prompt = Math.Max(0, usage.PromptTokens);
        var completion = Math.Max(0, usage.CompletionTokens);
        var total = usage.TotalTokens > 0 ? usage.TotalTokens : prompt + completion;
        outcome.PromptTokens += prompt;
        outcome.CompletionTokens += completion;
        outcome.TotalTokens += Math.Max(0, total);
    }

    /// <summary>Records one tool invocation (name, status, duration); arguments stay out of the audit log.</summary>
    private static void AuditTool(BiAgentTurnHost host, BiAgentTurnOptions options, AgentToolCall call,
        int stepIndex, AgentToolResult result, long startedAt)
    {
        try
        {
            var principal = host.Principal.Current;
            host.Audit.Record(new BiAuditEvent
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
                    ["runId"] = options.RunId,
                    ["sessionId"] = options.SessionId,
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

    private static string Clip(string text, int max) =>
        string.IsNullOrEmpty(text) || text.Length <= max ? text : text[..max] + "\n… (truncated)";

    private static string? FirstLine(string text)
    {
        var line = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return line.Length == 0 ? null : (line.Length <= 160 ? line : line[..160] + "…");
    }
}
