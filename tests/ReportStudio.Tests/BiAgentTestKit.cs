using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ReportStudio.Agent;
using ReportStudio.BiAgent;

namespace ReportStudio.Tests;

/// <summary>Shared fixtures for the standalone BI agent tests (temporary workspaces, fake models).</summary>
internal static class BiAgentTestKit
{
    public static string NewWorkspace()
    {
        var root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "biagent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    public static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); } catch { /* best effort */ }
    }

    public static string WriteKnowledge(string workspace, string relativePath, string markdown)
    {
        var path = Path.Combine(workspace, "knowledge", relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, markdown, new UTF8Encoding(false));
        return path;
    }

    /// <summary>Creates a small SQLite sales database inside the workspace and returns its full path.</summary>
    public static string CreateSalesDatabase(string workspace)
    {
        var dir = Path.Combine(workspace, "samples");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "sales.db");
        if (File.Exists(path)) File.Delete(path);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE orders (id INTEGER PRIMARY KEY, region TEXT, channel TEXT, amount REAL, order_date TEXT);
            INSERT INTO orders (region, channel, amount, order_date) VALUES
              ('华东','线上',100.0,'2026-01-05'),
              ('华东','线下',50.5,'2026-01-12'),
              ('华北','线上',80.25,'2026-01-08'),
              ('华南','线上',40.0,'2026-01-20'),
              ('华北','线下',30.25,'2026-01-25');
            CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT, region TEXT);
            INSERT INTO customers (name, region) VALUES ('甲公司','华东'),('乙公司','华北');
            """;
        command.ExecuteNonQuery();
        return path;
    }

    public static async Task<(AgentToolResult Result, JsonDocument Document)> CallTool(AgentTool tool, string json)
    {
        var document = JsonDocument.Parse(json);
        var result = await tool.Execute(document.RootElement, CancellationToken.None);
        return (result, document);
    }

    public static async Task<AgentToolResult> CallWorkspaceTool(BiWorkspace workspace, string name, string json)
    {
        var tool = workspace.Catalog.Find(name)
                   ?? DatabaseTools.Create(workspace).FirstOrDefault(item => item.Name == name)
                   ?? KnowledgeTools.Create(workspace).FirstOrDefault(item => item.Name == name)
                   ?? throw new InvalidOperationException("找不到工具：" + name);
        var (result, document) = await CallTool(tool, json);
        document.Dispose();
        return result;
    }

    public static AgentCompletion ToolCall(string name, string arguments, string id = "call_1") => new()
    {
        ToolCalls = { new AgentToolCall { Id = id, Name = name, Arguments = arguments } }
    };

    public static AgentCompletion Final(string content) => new() { Content = content };
}

/// <summary>Deterministic fake embedding service: three topic buckets plus a constant.</summary>
internal sealed class FakeEmbeddingClient : IEmbeddingClient
{
    private int _calls;

    public FakeEmbeddingClient(string model = "fake-embed") => Model = model;

    public string Model { get; }
    public int Calls => Volatile.Read(ref _calls);

    public Task<float[][]> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult(inputs.Select(Vector).ToArray());
    }

    public static float[] Vector(string text)
    {
        var sales = ContainsAny(text, "销售", "GMV", "gmv", "收入", "营收", "订单", "金额", "revenue", "sales") ? 1f : 0f;
        var logistics = ContainsAny(text, "物流", "配送", "快递", "时效", "发货", "签收", "shipping") ? 1f : 0f;
        var finance = ContainsAny(text, "毛利", "利润", "成本", "费用", "profit", "cost") ? 1f : 0f;
        return new[] { sales, logistics, finance, 0.05f };
    }

    private static bool ContainsAny(string text, params string[] words) =>
        words.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Scripted OpenAI-compatible chat client that dequeues canned completions and records prompts.</summary>
internal sealed class ScriptedChatClient : IChatCompletionClient
{
    private readonly ConcurrentQueue<AgentCompletion> _responses;

    public ScriptedChatClient(IEnumerable<AgentCompletion> responses) =>
        _responses = new ConcurrentQueue<AgentCompletion>(responses);

    public string Model => "fake-model";

    public List<List<AgentChatMessage>> Received { get; } = new();

    public Task<AgentCompletion> CompleteAsync(IReadOnlyList<AgentChatMessage> messages,
        IReadOnlyList<AgentToolSpec> tools, CancellationToken cancellationToken = default, string? sessionId = null)
    {
        lock (Received) Received.Add(messages.ToList());
        if (!_responses.TryDequeue(out var completion))
            throw new InvalidOperationException("ScriptedChatClient 没有更多预设响应。");
        return Task.FromResult(completion);
    }
}
