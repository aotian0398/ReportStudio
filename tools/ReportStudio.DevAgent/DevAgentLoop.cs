using System.Diagnostics;
using System.Text.Json;
using ReportStudio.Agent;

namespace ReportStudio.DevAgent;

public sealed class DevAgentStep
{
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "ok";
    public string? Summary { get; set; }
}

public sealed class DevAgentTurnResult
{
    public string Reply { get; set; } = "";
    public List<DevAgentStep> Steps { get; set; } = new();
    public int ModelCalls { get; set; }
    public bool Truncated { get; set; }
    public long ElapsedMs { get; set; }
}

/// <summary>
/// Standalone repository engineering agent loop: a plain tool-calling loop (OpenAI-compatible
/// model + WorkspaceTools) independent from the ReportStudio web application.
/// </summary>
public sealed class DevAgentLoop
{
    private readonly IChatCompletionClient _client;
    private readonly IReadOnlyList<DevAgentTool> _tools;
    private readonly Dictionary<string, DevAgentTool> _byName;
    private readonly IReadOnlyList<AgentToolSpec> _specs;
    private readonly string _systemPrompt;
    private readonly int _maxSteps;
    private readonly int _maxToolResultChars;

    public Action<DevAgentStep>? OnStep { get; set; }

    public DevAgentLoop(IChatCompletionClient client, IReadOnlyList<DevAgentTool> tools, string systemPrompt,
        int maxSteps = 24, int maxToolResultChars = 10_000)
    {
        _client = client;
        _tools = tools;
        _byName = tools.ToDictionary(tool => tool.Name, StringComparer.OrdinalIgnoreCase);
        _specs = tools.Select(tool => tool.ToSpec()).ToList();
        _systemPrompt = systemPrompt;
        _maxSteps = Math.Clamp(maxSteps, 1, 60);
        _maxToolResultChars = Math.Clamp(maxToolResultChars, 1000, 100_000);
    }

    public static string BuildSystemPrompt(string root, bool readOnly) => $$"""
        You are ReportStudio DevAgent, a standalone repository engineering agent working only inside this repository:
        {{root}}

        Mode: {{(readOnly ? "read-only (file writes and commands are disabled)" : "read/write (every write and command requires user approval unless auto-approved)")}}.

        How to work:
        1. Inspect before changing anything: use list_files / search_text / read_file (and README/CONTRIBUTING/docs when useful). Make purposeful, minimal tool calls.
        2. Follow the repository's existing structure, naming, patterns and conventions. Preserve unrelated user changes; never revert uncommitted work you did not make; never commit or push unless the user explicitly asks.
        3. For code changes: make exact, focused edits (replace_text for small changes, write_file for new files or full rewrites), keep comments/XML docs concise and only when they add value.
        4. Verify with real commands where possible: dotnet build/test, yarn lint/test/build; report actual failures honestly and iterate. Do not claim a check passed unless you ran it.
        5. Never invent files, symbols, test results or command output. If a tool fails or is denied, explain what is blocked and suggest a safe alternative.
        6. Keep secrets out of files/answers; never read or expose credentials. Paths outside the repository are forbidden.
        7. Answer in the same language as the user's latest message. Summarize what changed (files), how it was verified, and any remaining risks in a compact, practical format.

        Tool notes: commands run through an allowlist with no shell pipelines/redirection; write/edit/run_command may ask the user for approval and may be denied. If denied, continue with read-only analysis or tell the user what approval is needed.
        """;

    public async Task<DevAgentTurnResult> RunAsync(string task, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var result = new DevAgentTurnResult();
        var messages = new List<AgentChatMessage> { AgentChatMessage.System(_systemPrompt), AgentChatMessage.User(task) };
        var extraRounds = 0;
        for (var round = 0; round < _maxSteps + extraRounds; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var completion = await _client.CompleteAsync(messages, _specs, cancellationToken);
            result.ModelCalls++;
            if (completion.ToolCalls.Count == 0)
            {
                result.Reply = (completion.Content ?? "").Trim();
                if (result.Reply.Length == 0) result.Reply = "模型没有返回回答，请重试。";
                result.ElapsedMs = watch.ElapsedMilliseconds;
                return result;
            }

            // A model should not need more tool rounds than _maxSteps; give it one final summary call.
            var executable = completion.ToolCalls.Take(12).ToList();
            messages.Add(AgentChatMessage.Assistant(completion.Content, executable));
            foreach (var call in executable)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DevAgentToolResult toolResult;
                var tool = _byName.GetValueOrDefault(call.Name);
                if (tool is null)
                {
                    toolResult = DevAgentToolResult.Error($"未知工具：{call.Name}。可用工具：{string.Join(", ", _tools.Select(item => item.Name))}");
                }
                else
                {
                    try
                    {
                        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : call.Arguments);
                        if (document.RootElement.ValueKind != JsonValueKind.Object)
                            toolResult = DevAgentToolResult.Error("工具参数必须是 JSON 对象");
                        else
                            toolResult = await tool.Execute(document.RootElement, cancellationToken);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { toolResult = DevAgentToolResult.Error(ex.Message); }
                }
                messages.Add(AgentChatMessage.Tool(call.Id, call.Name, Clip(toolResult.Content, _maxToolResultChars)));
                var step = new DevAgentStep
                {
                    Name = call.Name,
                    Title = tool?.Title ?? call.Name,
                    Status = toolResult.Ok ? "ok" : "error",
                    Summary = toolResult.Summary
                };
                result.Steps.Add(step);
                try { OnStep?.Invoke(step); } catch { /* trace output must never fail the turn */ }
            }
            if (round == _maxSteps - 1)
            {
                messages.Add(AgentChatMessage.User(
                    "Tool-call budget exhausted. Do not call more tools. Summarize what you found or changed, how it was verified, and what remains."));
                extraRounds = 1;
            }
        }

        // Fallback final call without tools.
        var final = await _client.CompleteAsync(messages, Array.Empty<AgentToolSpec>(), cancellationToken);
        result.Reply = (final.Content ?? "").Trim();
        if (result.Reply.Length == 0) result.Reply = "已达到最大工具调用轮数，模型没有给出最终回答。";
        result.Truncated = true;
        result.ElapsedMs = watch.ElapsedMilliseconds;
        return result;
    }

    private static string Clip(string text, int max) =>
        string.IsNullOrEmpty(text) || text.Length <= max ? text : text[..max] + "\n… (truncated)";
}
