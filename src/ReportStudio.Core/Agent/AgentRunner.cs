using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ReportStudio.Localization;

namespace ReportStudio.Agent;

/// <summary>
/// Runs one user turn: sends the conversation to the model, executes requested tools against the
/// scoped ReportStudio services, feeds results back, and repeats until the model answers.
/// </summary>
public sealed class AgentRunner
{
    private readonly IChatCompletionClient _client;
    private readonly AgentToolCatalog _catalog;
    private readonly AgentOptions _options;
    private readonly IAgentSkillStore? _skills;

    public AgentRunner(IChatCompletionClient client, AgentToolCatalog catalog, AgentOptions options,
        IAgentSkillStore? skills = null)
    {
        _client = client;
        _catalog = catalog;
        _options = options;
        _skills = skills;
    }

    public async Task<AgentTurnResult> RunAsync(
        string prompt,
        IReadOnlyList<AgentHistoryItem>? history = null,
        string? project = null,
        string? sessionId = null,
        CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var resolvedSessionId = string.IsNullOrWhiteSpace(sessionId)
            ? "ses_" + Guid.NewGuid().ToString("N")
            : sessionId.Trim();
        var result = new AgentTurnResult { Model = _client.Model, SessionId = resolvedSessionId };
        IReadOnlyList<AgentSkill> skills;
        try
        {
            skills = _skills is null ? Array.Empty<AgentSkill>() : AgentSkills.Applicable(_skills.List(), project);
        }
        catch
        {
            // A broken skills file must never block the assistant; the turn proceeds without skills.
            skills = Array.Empty<AgentSkill>();
        }
        using var projectScope = _catalog.UseProject(project);
        var messages = new List<AgentChatMessage>
        {
            AgentChatMessage.System(AgentPrompt.Build(project, DateTime.Now, _options.Instructions, skills, _options.OutputSql))
        };

        var historyLimit = Math.Clamp(_options.MaxHistoryMessages, 0, 40);
        var past = (history ?? Array.Empty<AgentHistoryItem>())
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Content) &&
                           (string.Equals(item.Role, "user", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase)))
            .TakeLast(historyLimit)
            .ToList();
        var historyBudget = Math.Clamp(_options.MaxHistoryChars, 0, 1_000_000);
        if (historyBudget > 0 && past.Count > 0)
        {
            // Keep the newest history that fits the character budget (oldest turns fall out first).
            var kept = new List<(AgentHistoryItem Item, string Content)>();
            var used = 0;
            for (var i = past.Count - 1; i >= 0; i--)
            {
                var text = AgentJson.Truncate(past[i].Content.Trim(), 6000);
                var remaining = historyBudget - used;
                if (remaining <= 0) break;
                if (text.Length > remaining)
                {
                    var shortened = AgentJson.Truncate(text, remaining);
                    if (shortened.Length > 0)
                    {
                        kept.Add((past[i], shortened));
                        used += shortened.Length;
                    }
                    break;
                }
                kept.Add((past[i], text));
                used += text.Length;
            }
            kept.Reverse();
            foreach (var entry in kept)
            {
                messages.Add(new AgentChatMessage
                {
                    Role = string.Equals(entry.Item.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user",
                    Content = entry.Content
                });
            }
        }
        else
        {
            foreach (var item in past)
            {
                messages.Add(new AgentChatMessage
                {
                    Role = string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user",
                    Content = AgentJson.Truncate(item.Content.Trim(), 6000)
                });
            }
        }
        messages.Add(AgentChatMessage.User(prompt));

        var specs = _catalog.Specs;
        var maxSteps = Math.Clamp(_options.MaxSteps, 1, 12);
        var extraRounds = 0;
        var draftRetryUsed = false;
        for (var round = 0; round < maxSteps + extraRounds; round++)
        {
            var completion = await _client.CompleteAsync(messages, specs, cancellationToken, resolvedSessionId);
            if (completion.ToolCalls.Count == 0)
            {
                var reply = (completion.Content ?? "").Trim();
                // Some models describe a "dashboard draft card" in prose without calling any tool.
                // No tool call means no artifact, so the UI has no card and no Save button. Give the
                // model exactly one corrective round to actually call draft_definition.
                if (!draftRetryUsed && ClaimsMissingDraftCard(reply, result))
                {
                    draftRetryUsed = true;
                    extraRounds = 1;
                    messages.Add(AgentChatMessage.Assistant(completion.Content));
                    messages.Add(AgentChatMessage.User(DraftRetryPrompt));
                    continue;
                }
                result.Reply = reply;
                if (result.Reply.Length == 0) result.Reply = Loc.T("模型没有返回回答，请重试。");
                if (!_options.OutputSql) AgentSqlOutput.Redact(result);
                result.ElapsedMs = watch.ElapsedMilliseconds;
                return result;
            }

            messages.Add(AgentChatMessage.Assistant(completion.Content, completion.ToolCalls));
            foreach (var call in completion.ToolCalls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (argumentsNode, argsJson, parseError) = NormalizeArguments(call.Arguments);
                var tool = _catalog.Find(call.Name);
                AgentToolResult toolResult;
                if (tool is null)
                {
                    toolResult = AgentToolResult.Error(
                        $"未知工具：{call.Name}。可用工具：{string.Join(", ", _catalog.Tools.Select(t => t.Name))}");
                }
                else if (parseError is not null)
                {
                    toolResult = AgentToolResult.Error(parseError);
                }
                else
                {
                    try
                    {
                        using var document = JsonDocument.Parse(argsJson);
                        toolResult = await tool.Execute(document.RootElement, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        toolResult = AgentToolResult.Error(ex.Message);
                    }
                }

                var toolResultLimit = Math.Clamp(_options.MaxToolResultChars, 0, 1_000_000);
                var toolContentForModel = toolResultLimit > 0
                    ? AgentJson.Truncate(toolResult.Content, toolResultLimit)
                    : toolResult.Content;
                messages.Add(AgentChatMessage.Tool(call.Id, call.Name, toolContentForModel));
                result.Steps.Add(new AgentStep
                {
                    Name = call.Name,
                    Title = tool?.Title ?? call.Name,
                    Status = toolResult.Ok ? "ok" : "error",
                    Summary = toolResult.Summary,
                    Arguments = argumentsNode,
                    Result = toolResult.View ?? ParseNode(toolResult.Content)
                });
                if (toolResult.Artifacts is { Count: > 0 })
                {
                    foreach (var artifact in toolResult.Artifacts) AddArtifact(result, artifact);
                }
                else if (toolResult.Artifact is not null)
                {
                    AddArtifact(result, toolResult.Artifact);
                }
            }
        }

        // The model used up its tool rounds while still asking for tools. Make one final call
        // without tools so it can summarize whatever it already learned.
        var final = await _client.CompleteAsync(messages, Array.Empty<AgentToolSpec>(), cancellationToken, resolvedSessionId);
        result.Reply = (final.Content ?? "").Trim();
        if (result.Reply.Length == 0) result.Reply = AgentPrompt.MaxStepsFallback;
        if (!_options.OutputSql) AgentSqlOutput.Redact(result);
        result.Truncated = true;
        result.ElapsedMs = watch.ElapsedMilliseconds;
        return result;
    }

    private const string DraftRetryPrompt =
        "System check: your previous message claimed a draft/card was generated, but no such card was " +
        "returned by any tool in this turn, so the UI shows no card and no Save button. Do not answer " +
        "in text only. If the user asked for a dashboard or chart/card, call test_definition with " +
        "kind=\"dashboard\" (optional), then call draft_definition with kind=\"dashboard\" and a complete " +
        "DashboardDefinition JSON (id, name, project, width, height, canvases with id/name/cards; each " +
        "card has id, type, title, x, y, w, h and its metricId/metricIds/tableId/chartType bindings). " +
        "For other drafts call draft_definition, and for templates call create_template_draft. If you " +
        "truly cannot create the draft, say clearly that no card was generated and never tell the user " +
        "to click Save/Cancel.";

    private static bool ClaimsMissingDraftCard(string reply, AgentTurnResult result)
    {
        if (string.IsNullOrWhiteSpace(reply)) return false;
        if (!Regex.IsMatch(reply, @"已生成|已创建|已重新生成|已返回.{0,10}卡片|请在卡片|点「Save|点「保存|点击.{0,6}保存|确认并保存"))
            return false;

        var claimsDashboard = reply.Contains("看板草稿", StringComparison.Ordinal) ||
                              reply.Contains("看板卡片", StringComparison.Ordinal) ||
                              reply.Contains("dashboard draft", StringComparison.OrdinalIgnoreCase) ||
                              reply.Contains("dashboard card", StringComparison.OrdinalIgnoreCase);
        if (claimsDashboard)
        {
            var hasDashboardDraft = result.Artifacts.Any(artifact => artifact.Kind == "definitionDraft" &&
                string.Equals(artifact.Data?["definitionKind"]?.GetValue<string>(), "dashboard",
                    StringComparison.OrdinalIgnoreCase));
            return !hasDashboardDraft;
        }

        var hasDraft = result.Artifacts.Any(artifact => artifact.Kind is "definitionDraft" or "templateDraft");
        return !hasDraft && Regex.IsMatch(reply, @"已生成.{0,20}(草稿|卡片)|已返回.{0,10}(草稿|卡片)|草稿卡片");
    }

    /// <summary>
    /// Adds one artifact to the turn. A definition validated by test_definition and then drafted
    /// by draft_definition in the same turn is the same proposal: keep only the latest card.
    /// </summary>
    private static void AddArtifact(AgentTurnResult result, AgentArtifact artifact)
    {
        if (artifact.Kind == "definitionDraft")
        {
            var index = result.Artifacts.FindIndex(existing => SameDefinitionDraft(existing, artifact));
            if (index >= 0)
            {
                result.Artifacts[index] = artifact;
                return;
            }
        }
        result.Artifacts.Add(artifact);
    }

    private static bool SameDefinitionDraft(AgentArtifact left, AgentArtifact right)
    {
        if (left.Kind != "definitionDraft" || right.Kind != "definitionDraft") return false;
        var leftKind = left.Data?["definitionKind"]?.GetValue<string>();
        var rightKind = right.Data?["definitionKind"]?.GetValue<string>();
        if (!string.Equals(leftKind, rightKind, StringComparison.OrdinalIgnoreCase)) return false;
        var leftDefinition = left.Data?["definition"];
        var rightDefinition = right.Data?["definition"];
        if (leftDefinition is null || rightDefinition is null) return false;
        // A later proposal for the same definition in one turn supersedes the earlier one
        // (for example: draft_definition, then arrange_dashboard to clean up its layout).
        if (leftDefinition is JsonObject leftObject && rightDefinition is JsonObject rightObject)
        {
            var leftId = leftObject["id"]?.GetValue<string>();
            var rightId = rightObject["id"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(leftId) &&
                string.Equals(leftId, rightId, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return JsonNode.DeepEquals(leftDefinition, rightDefinition);
    }

    private static (JsonNode? Node, string Json, string? Error) NormalizeArguments(string? raw)
    {
        var text = string.IsNullOrWhiteSpace(raw) ? "{}" : raw!.Trim();
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return (JsonValue.Create(AgentJson.Truncate(text, 2000)), "{}", "工具参数必须是 JSON 对象。");
            return (JsonNode.Parse(text), text, null);
        }
        catch (JsonException)
        {
            return (JsonValue.Create(AgentJson.Truncate(text, 2000)), "{}", "工具参数不是有效的 JSON 对象。");
        }
    }

    private static JsonNode? ParseNode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); }
        catch (JsonException) { return JsonValue.Create(text); }
    }
}
