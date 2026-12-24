using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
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

    public AgentRunner(IChatCompletionClient client, AgentToolCatalog catalog, AgentOptions options)
    {
        _client = client;
        _catalog = catalog;
        _options = options;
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
        var messages = new List<AgentChatMessage>
        {
            AgentChatMessage.System(AgentPrompt.Build(project, DateTime.Now, _options.Instructions))
        };

        var historyLimit = Math.Clamp(_options.MaxHistoryMessages, 0, 40);
        var past = (history ?? Array.Empty<AgentHistoryItem>())
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Content) &&
                           (string.Equals(item.Role, "user", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase)))
            .TakeLast(historyLimit)
            .ToList();
        foreach (var item in past)
        {
            messages.Add(new AgentChatMessage
            {
                Role = string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user",
                Content = AgentJson.Truncate(item.Content.Trim(), 6000)
            });
        }
        messages.Add(AgentChatMessage.User(prompt));

        var specs = _catalog.Specs;
        var maxSteps = Math.Clamp(_options.MaxSteps, 1, 12);
        for (var round = 0; round < maxSteps; round++)
        {
            var completion = await _client.CompleteAsync(messages, specs, cancellationToken, resolvedSessionId);
            if (completion.ToolCalls.Count == 0)
            {
                result.Reply = (completion.Content ?? "").Trim();
                if (result.Reply.Length == 0) result.Reply = Loc.T("模型没有返回回答，请重试。");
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

                messages.Add(AgentChatMessage.Tool(call.Id, call.Name, toolResult.Content));
                result.Steps.Add(new AgentStep
                {
                    Name = call.Name,
                    Title = tool?.Title ?? call.Name,
                    Status = toolResult.Ok ? "ok" : "error",
                    Summary = toolResult.Summary,
                    Arguments = argumentsNode,
                    Result = toolResult.View ?? ParseNode(toolResult.Content)
                });
                if (toolResult.Artifact is not null) result.Artifacts.Add(toolResult.Artifact);
            }
        }

        // The model used up its tool rounds while still asking for tools. Make one final call
        // without tools so it can summarize whatever it already learned.
        var final = await _client.CompleteAsync(messages, Array.Empty<AgentToolSpec>(), cancellationToken, resolvedSessionId);
        result.Reply = (final.Content ?? "").Trim();
        if (result.Reply.Length == 0) result.Reply = AgentPrompt.MaxStepsFallback;
        result.Truncated = true;
        result.ElapsedMs = watch.ElapsedMilliseconds;
        return result;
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
