using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ReportStudio.Agent;

/// <summary>Shared JSON settings for agent messages, tool payloads and draft artifacts.</summary>
public static class AgentJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, Options);

    public static string Text(object? value) => JsonSerializer.Serialize(value, Options);

    public static string Truncate(string? text, int max)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max) return text ?? "";
        return text[..Math.Max(0, max - 1)] + "…";
    }
}

/// <summary>One function the model may call. ParametersJson is a JSON Schema object.</summary>
public sealed class AgentToolSpec
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string ParametersJson { get; set; } = "{\"type\":\"object\",\"properties\":{}}";
}

/// <summary>A tool call requested by the model.</summary>
public sealed class AgentToolCall
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Arguments { get; set; } = "{}";
}

/// <summary>Provider-neutral chat message (user / assistant / tool).</summary>
public sealed class AgentChatMessage
{
    public string Role { get; set; } = "user";
    public string? Content { get; set; }
    public List<AgentToolCall>? ToolCalls { get; set; }
    public string? ToolCallId { get; set; }
    public string? Name { get; set; }
    /// <summary>Optional image data URLs (data:image/png;base64,...) sent as OpenAI content parts.</summary>
    public List<string>? ImageDataUrls { get; set; }

    public static AgentChatMessage System(string content) => new() { Role = "system", Content = content };
    public static AgentChatMessage User(string content) => new() { Role = "user", Content = content };
    public static AgentChatMessage UserWithImages(string content, IEnumerable<string> imageDataUrls) => new()
    {
        Role = "user",
        Content = content,
        ImageDataUrls = imageDataUrls.ToList()
    };
    public static AgentChatMessage Assistant(string? content, List<AgentToolCall>? toolCalls = null) =>
        new() { Role = "assistant", Content = content, ToolCalls = toolCalls };
    public static AgentChatMessage Tool(string callId, string name, string content) =>
        new() { Role = "tool", ToolCallId = callId, Name = name, Content = content };
}

/// <summary>One completion returned by a chat model.</summary>
/// <summary>Token counts reported by the model provider for one completion (all 0 when unknown).</summary>
public sealed class AgentUsage
{
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int TotalTokens { get; set; }
}

public sealed class AgentCompletion
{
    public string? Content { get; set; }
    public List<AgentToolCall> ToolCalls { get; set; } = new();
    public string FinishReason { get; set; } = "";
    /// <summary>Provider-reported token usage; null when the provider did not return a usage block.</summary>
    public AgentUsage? Usage { get; set; }
}

/// <summary>Chat-completions client abstraction (implemented by the OpenAI-compatible client and test fakes).</summary>
public interface IChatCompletionClient
{
    string Model { get; }

    /// <param name="sessionId">
    /// Stable id for one browser conversation; providers such as OpenCode Go use it for routing
    /// and prompt caching. Null means "no session header".
    /// </param>
    Task<AgentCompletion> CompleteAsync(
        IReadOnlyList<AgentChatMessage> messages,
        IReadOnlyList<AgentToolSpec> tools,
        CancellationToken cancellationToken = default,
        string? sessionId = null);
}

public sealed class AgentException : Exception
{
    public int? StatusCode { get; }

    public AgentException(string message, int? statusCode = null, Exception? inner = null) : base(message, inner)
    {
        StatusCode = statusCode;
    }
}

/// <summary>One previous user/assistant message sent by the browser as conversation context.</summary>
public sealed class AgentHistoryItem
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
}

/// <summary>Result of one user turn.</summary>
public sealed class AgentTurnResult
{
    public string Reply { get; set; } = "";
    public List<AgentStep> Steps { get; set; } = new();
    public List<AgentArtifact> Artifacts { get; set; } = new();
    public string Model { get; set; } = "";
    /// <summary>Conversation session id used for the provider's session header.</summary>
    public string SessionId { get; set; } = "";
    public bool Truncated { get; set; }
    public long ElapsedMs { get; set; }
}

/// <summary>One tool call executed during the turn, for the collapsible activity trace in the UI.</summary>
public sealed class AgentStep
{
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "ok";
    public string? Summary { get; set; }
    public JsonNode? Arguments { get; set; }
    public JsonNode? Result { get; set; }
}

/// <summary>Artifacts shown as interactive cards: definition drafts, template drafts and query results.</summary>
public sealed class AgentArtifact
{
    public string Id { get; set; } = "";
    /// <summary>definitionDraft | templateDraft | dataResult</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Summary { get; set; }
    public JsonNode? Data { get; set; }
}

public sealed class AgentToolResult
{
    /// <summary>JSON/text content sent back to the model as the tool message.</summary>
    public string Content { get; init; } = "{}";
    public bool Ok { get; init; } = true;
    public string? Summary { get; init; }
    /// <summary>Optional structured view for the UI; defaults to the parsed Content.</summary>
    public JsonNode? View { get; init; }
    public AgentArtifact? Artifact { get; init; }
    /// <summary>Several interactive artifacts produced by one tool call (for example a report package).</summary>
    public List<AgentArtifact>? Artifacts { get; init; }

    public static AgentToolResult Error(string message) => new()
    {
        Ok = false,
        Content = AgentJson.Node(new { error = message })!.ToJsonString(AgentJson.Options),
        Summary = null
    };
}
