using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using ReportStudio.Agent;

namespace ReportStudio.BiAgent;

/// <summary>Keys used in <see cref="AdditionalPropertiesDictionary"/> when messages travel through Microsoft.Extensions.AI.</summary>
public static class BiChatKeys
{
    /// <summary>Stable conversation id forwarded to providers that route / cache by session.</summary>
    public const string SessionId = "reportstudio.sessionId";
}

/// <summary>
/// Exposes the existing <see cref="IChatCompletionClient"/> (local OpenAI-compatible client and test
/// fakes) as a Microsoft.Extensions.AI <see cref="IChatClient"/> so middleware such as logging,
/// OpenTelemetry or a future Agent Framework agent can wrap it without changing the local loop.
/// </summary>
public sealed class CoreChatClientAdapter : IChatClient
{
    private readonly IChatCompletionClient _inner;

    public CoreChatClientAdapter(IChatCompletionClient inner) =>
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var request = messages.Select(BiAiMapper.ToAgentMessage).ToList();
        var tools = BiAiMapper.ToAgentToolSpecs(options?.Tools);
        var sessionId = BiAiMapper.GetSessionId(options);
        var completion = await _inner.CompleteAsync(request, tools, cancellationToken, sessionId);
        return BiAiMapper.ToChatResponse(completion, _inner.Model);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // The underlying client is request/response only: emit the whole completion as one update.
        var response = await GetResponseAsync(messages, options, cancellationToken);
        var message = response.Messages.FirstOrDefault();
        var contents = message?.Contents.ToList() ?? new List<AIContent>();
        yield return new ChatResponseUpdate(ChatRole.Assistant, contents)
        {
            FinishReason = response.FinishReason,
            ModelId = response.ModelId,
            ResponseId = response.ResponseId
        };
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceKey is not null) return null;
        if (serviceType == typeof(IChatCompletionClient)) return _inner;
        if (serviceType == typeof(IChatClient)) return this;
        if (serviceType == typeof(ChatClientMetadata))
            return new ChatClientMetadata("ReportStudio", null, _inner.Model);
        return null;
    }

    public void Dispose()
    {
        // The wrapped client is owned by the caller.
    }
}

/// <summary>
/// Reverse adapter: lets the existing tool-calling loop consume any Microsoft.Extensions.AI
/// <see cref="IChatClient"/> (for example a Microsoft Agent Framework / enterprise worker client)
/// without changing <see cref="BiAgentRunner"/>.
/// </summary>
public sealed class ChatClientCompletionAdapter : IChatCompletionClient
{
    private readonly IChatClient _client;
    private readonly string _model;

    public ChatClientCompletionAdapter(IChatClient client, string? model = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _model = (model ?? client.GetService<ChatClientMetadata>()?.DefaultModelId ?? "").Trim();
    }

    public string Model => _model;

    public async Task<AgentCompletion> CompleteAsync(IReadOnlyList<AgentChatMessage> messages,
        IReadOnlyList<AgentToolSpec> tools, CancellationToken cancellationToken = default, string? sessionId = null)
    {
        var request = messages.Select(BiAiMapper.ToChatMessage).ToList();
        var options = new ChatOptions();
        if (tools.Count > 0)
            options.Tools = tools.Select(BiAiMapper.ToAITool).ToList<AITool>();
        if (!string.IsNullOrWhiteSpace(sessionId))
            options.AdditionalProperties = new AdditionalPropertiesDictionary { [BiChatKeys.SessionId] = sessionId };
        var response = await _client.GetResponseAsync(request, options, cancellationToken);
        return BiAiMapper.ToAgentCompletion(response);
    }
}

/// <summary>Exposes the local <see cref="IEmbeddingClient"/> as a Microsoft.Extensions.AI embedding generator.</summary>
public sealed class CoreEmbeddingGeneratorAdapter : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly IEmbeddingClient _inner;

    public CoreEmbeddingGeneratorAdapter(IEmbeddingClient inner) =>
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public string Model => _inner.Model;

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var inputs = values.Select(value => value ?? "").ToList();
        if (inputs.Count == 0) return new GeneratedEmbeddings<Embedding<float>>();
        var vectors = await _inner.EmbedAsync(inputs, cancellationToken);
        return new GeneratedEmbeddings<Embedding<float>>(
            vectors.Select(vector => new Embedding<float>(vector ?? Array.Empty<float>())));
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceKey is not null) return null;
        if (serviceType == typeof(IEmbeddingClient)) return _inner;
        if (serviceType == typeof(IEmbeddingGenerator<string, Embedding<float>>)) return this;
        if (serviceType == typeof(EmbeddingGeneratorMetadata))
            return new EmbeddingGeneratorMetadata("ReportStudio", null, _inner.Model);
        return null;
    }

    public void Dispose()
    {
        // The wrapped client is owned by the caller.
    }
}

/// <summary>
/// Wraps an <see cref="AgentTool"/> as a callable Microsoft.Extensions.AI <see cref="AIFunction"/> whose
/// JSON schema is exactly the tool's own <see cref="AgentTool.ParametersJson"/>.
/// </summary>
public sealed class AgentToolFunction : AIFunction
{
    private readonly JsonElement _schema;

    public AgentToolFunction(AgentTool tool)
    {
        Tool = tool ?? throw new ArgumentNullException(nameof(tool));
        _schema = BiAiMapper.ParseSchema(tool.ParametersJson);
    }

    public AgentTool Tool { get; }

    public override string Name => Tool.Name;
    public override string Description => Tool.Description;
    public override JsonElement JsonSchema => _schema;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments,
        CancellationToken cancellationToken = default)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in arguments) payload[pair.Key] = pair.Value;
        var element = JsonSerializer.SerializeToElement(payload, ToolJson.Options);
        return await Tool.Execute(element, cancellationToken);
    }
}

/// <summary>Factory helpers that build Microsoft.Extensions.AI pipelines around the local clients.</summary>
public static class BiAiPipeline
{
    public const string TelemetrySourceName = "ReportStudio.BiAgent";

    /// <summary>Wraps a chat client with logging and OpenTelemetry middleware (loop stays unchanged).</summary>
    public static IChatClient CreateChatClient(IChatCompletionClient client, ILoggerFactory? loggerFactory = null,
        bool openTelemetry = true, string sourceName = TelemetrySourceName)
    {
        var builder = new ChatClientBuilder(new CoreChatClientAdapter(client));
        if (loggerFactory is not null) builder.UseLogging(loggerFactory);
        if (openTelemetry) builder.UseOpenTelemetry(loggerFactory, sourceName);
        return builder.Build();
    }

    /// <summary>Wraps an embedding client with logging and OpenTelemetry middleware.</summary>
    public static IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(IEmbeddingClient client,
        ILoggerFactory? loggerFactory = null, bool openTelemetry = true, string sourceName = TelemetrySourceName)
    {
        var builder = new EmbeddingGeneratorBuilder<string, Embedding<float>>(new CoreEmbeddingGeneratorAdapter(client));
        if (loggerFactory is not null) builder.UseLogging(loggerFactory);
        if (openTelemetry) builder.UseOpenTelemetry(loggerFactory, sourceName);
        return builder.Build();
    }
}

/// <summary>Message and tool conversion between the local agent types and Microsoft.Extensions.AI.</summary>
internal static class BiAiMapper
{
    private static readonly JsonElement EmptySchema = ParseSchema("{\"type\":\"object\",\"properties\":{}}");

    public static ChatMessage ToChatMessage(AgentChatMessage message)
    {
        var role = (message.Role ?? "user").Trim().ToLowerInvariant() switch
        {
            "system" => ChatRole.System,
            "assistant" => ChatRole.Assistant,
            "tool" => ChatRole.Tool,
            _ => ChatRole.User
        };
        var contents = new List<AIContent>();
        if (role == ChatRole.Tool)
        {
            contents.Add(new FunctionResultContent(message.ToolCallId ?? message.Name ?? "", message.Content ?? ""));
        }
        else
        {
            if (!string.IsNullOrEmpty(message.Content)) contents.Add(new TextContent(message.Content));
            if (role == ChatRole.Assistant && message.ToolCalls is { Count: > 0 })
            {
                foreach (var call in message.ToolCalls)
                {
                    var arguments = ParseArguments(call.Arguments);
                    contents.Add(new FunctionCallContent(call.Id ?? "", call.Name ?? "", arguments));
                }
            }
            if (role == ChatRole.User && message.ImageDataUrls is { Count: > 0 })
            {
                foreach (var dataUrl in message.ImageDataUrls)
                {
                    if (TryParseImageDataUrl(dataUrl, out var image)) contents.Add(image);
                }
            }
        }
        var chat = new ChatMessage(role, contents);
        if (!string.IsNullOrWhiteSpace(message.Name)) chat.AuthorName = message.Name;
        return chat;
    }

    public static AgentChatMessage ToAgentMessage(ChatMessage message)
    {
        if (message.Role == ChatRole.Tool)
        {
            var result = message.Contents.OfType<FunctionResultContent>().FirstOrDefault();
            var text = result?.Result?.ToString() ?? message.Text ?? "";
            var name = string.IsNullOrWhiteSpace(message.AuthorName) ? result?.CallId ?? "" : message.AuthorName;
            return AgentChatMessage.Tool(result?.CallId ?? "", name, text);
        }
        var role = message.Role == ChatRole.System ? "system" : message.Role == ChatRole.Assistant ? "assistant" : "user";
        var agent = new AgentChatMessage { Role = role, Content = message.Text };
        if (role == "assistant")
        {
            var calls = message.Contents.OfType<FunctionCallContent>().Select(call => new AgentToolCall
            {
                Id = call.CallId ?? "",
                Name = call.Name ?? "",
                Arguments = SerializeArguments(call.Arguments)
            }).ToList();
            if (calls.Count > 0) agent.ToolCalls = calls;
        }
        if (role == "user")
        {
            var images = new List<string>();
            foreach (var data in message.Contents.OfType<DataContent>())
            {
                var url = ToImageDataUrl(data);
                if (url is not null) images.Add(url);
            }
            if (images.Count > 0) agent.ImageDataUrls = images;
        }
        return agent;
    }

    public static List<AgentToolSpec> ToAgentToolSpecs(IEnumerable<AITool>? tools)
    {
        var specs = new List<AgentToolSpec>();
        if (tools is null) return specs;
        foreach (var tool in tools)
        {
            var schema = tool is AIFunctionDeclaration declaration ? declaration.JsonSchema : EmptySchema;
            specs.Add(new AgentToolSpec
            {
                Name = tool.Name,
                Description = tool.Description ?? "",
                ParametersJson = schema.ValueKind == JsonValueKind.Undefined ? EmptySchema.GetRawText() : schema.GetRawText()
            });
        }
        return specs;
    }

    public static AIFunctionDeclaration ToAITool(AgentToolSpec spec) =>
        AIFunctionFactory.CreateDeclaration(spec.Name, spec.Description, ParseSchema(spec.ParametersJson));

    public static string? GetSessionId(ChatOptions? options)
    {
        if (options?.AdditionalProperties is { } properties &&
            properties.TryGetValue(BiChatKeys.SessionId, out var value))
            return value?.ToString();
        return null;
    }

    public static ChatResponse ToChatResponse(AgentCompletion completion, string model)
    {
        var contents = new List<AIContent>();
        if (!string.IsNullOrEmpty(completion.Content)) contents.Add(new TextContent(completion.Content));
        foreach (var call in completion.ToolCalls ?? new List<AgentToolCall>())
            contents.Add(new FunctionCallContent(call.Id ?? "", call.Name ?? "", ParseArguments(call.Arguments)));
        var message = new ChatMessage(ChatRole.Assistant, contents);
        return new ChatResponse(message)
        {
            FinishReason = string.IsNullOrWhiteSpace(completion.FinishReason)
                ? null
                : new ChatFinishReason(completion.FinishReason),
            ModelId = string.IsNullOrWhiteSpace(model) ? null : model,
            Usage = completion.Usage is null ? null : new UsageDetails
            {
                InputTokenCount = completion.Usage.PromptTokens,
                OutputTokenCount = completion.Usage.CompletionTokens,
                TotalTokenCount = completion.Usage.TotalTokens
            }
        };
    }

    public static AgentCompletion ToAgentCompletion(ChatResponse response)
    {
        var completion = new AgentCompletion { FinishReason = response.FinishReason?.Value ?? "" };
        var text = new StringBuilder();
        foreach (var message in response.Messages)
        {
            foreach (var content in message.Contents)
            {
                switch (content)
                {
                    case TextContent { Text: { Length: > 0 } value }:
                        text.Append(value);
                        break;
                    case FunctionCallContent call:
                        completion.ToolCalls.Add(new AgentToolCall
                        {
                            Id = call.CallId ?? "",
                            Name = call.Name ?? "",
                            Arguments = SerializeArguments(call.Arguments)
                        });
                        break;
                }
            }
        }
        if (text.Length == 0 && !string.IsNullOrEmpty(response.Text)) text.Append(response.Text);
        completion.Content = text.Length > 0 ? text.ToString() : null;
        if (response.Usage is { } usage)
        {
            var prompt = (int)Math.Clamp(usage.InputTokenCount ?? 0, 0, int.MaxValue);
            var output = (int)Math.Clamp(usage.OutputTokenCount ?? 0, 0, int.MaxValue);
            var total = (int)Math.Clamp(usage.TotalTokenCount ?? (long)prompt + output, 0, int.MaxValue);
            completion.Usage = new AgentUsage { PromptTokens = prompt, CompletionTokens = output, TotalTokens = total };
        }
        return completion;
    }

    public static JsonElement ParseSchema(string? json)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json)
                ? "{\"type\":\"object\",\"properties\":{}}"
                : json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            using var fallback = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}");
            return fallback.RootElement.Clone();
        }
    }

    private static IDictionary<string, object?> ParseArguments(string? json)
    {
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return arguments;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return arguments;
            foreach (var property in document.RootElement.EnumerateObject())
                arguments[property.Name] = property.Value.Clone();
        }
        catch (JsonException)
        {
            // Tool arguments that are not valid JSON reach the tool as empty arguments.
        }
        return arguments;
    }

    private static string SerializeArguments(IDictionary<string, object?>? arguments) =>
        arguments is null || arguments.Count == 0 ? "{}" : JsonSerializer.Serialize(arguments, ToolJson.Options);

    private static bool TryParseImageDataUrl(string? dataUrl, out DataContent content)
    {
        content = null!;
        if (string.IsNullOrWhiteSpace(dataUrl)) return false;
        var comma = dataUrl.IndexOf(',');
        if (comma < 0 || !dataUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return false;
        var header = dataUrl[5..comma];
        if (!header.Contains(";base64", StringComparison.OrdinalIgnoreCase)) return false;
        var mediaType = header.Split(';')[0].Trim();
        if (mediaType.Length == 0) mediaType = "image/png";
        try
        {
            var bytes = Convert.FromBase64String(dataUrl[(comma + 1)..]);
            content = new DataContent(new ReadOnlyMemory<byte>(bytes), mediaType);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string? ToImageDataUrl(DataContent content)
    {
        try
        {
            var bytes = content.Data;
            if (bytes.IsEmpty) return null;
            var mediaType = string.IsNullOrWhiteSpace(content.MediaType) ? "image/png" : content.MediaType;
            return $"data:{mediaType};base64,{Convert.ToBase64String(bytes.ToArray())}";
        }
        catch
        {
            return null;
        }
    }
}
