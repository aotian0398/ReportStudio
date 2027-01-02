using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ReportStudio.Agent;

/// <summary>
/// Minimal client for OpenAI-compatible <c>/chat/completions</c> providers (OpenAI, Azure OpenAI
/// compatible gateways, Ollama, vLLM, DeepSeek, Qwen gateways, OpenCode, ...). It supports text
/// content, function tool calls, configured extra HTTP headers and a per-conversation session header.
/// </summary>
public sealed class OpenAiCompatibleChatClient : IChatCompletionClient
{
    private readonly HttpClient _http;
    private readonly AgentOptions _options;

    public OpenAiCompatibleChatClient(HttpClient http, AgentOptions options)
    {
        _http = http;
        _options = options;
    }

    public string Model => _options.Model;

    public async Task<AgentCompletion> CompleteAsync(
        IReadOnlyList<AgentChatMessage> messages,
        IReadOnlyList<AgentToolSpec> tools,
        CancellationToken cancellationToken = default,
        string? sessionId = null)
    {
        var payload = new JsonObject
        {
            ["model"] = _options.Model,
            ["messages"] = BuildMessages(messages)
        };
        if (_options.Temperature >= 0) payload["temperature"] = _options.Temperature;
        if (_options.MaxTokens > 0) payload["max_tokens"] = _options.MaxTokens;
        if (!string.IsNullOrWhiteSpace(_options.ReasoningEffort))
            payload["reasoning_effort"] = _options.ReasoningEffort.Trim().ToLowerInvariant();
        if (tools.Count > 0)
        {
            var specs = new JsonArray();
            foreach (var tool in tools)
            {
                JsonNode? parameters;
                try { parameters = JsonNode.Parse(tool.ParametersJson); }
                catch (JsonException) { parameters = new JsonObject(); }
                specs.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = parameters ?? new JsonObject()
                    }
                });
            }
            payload["tools"] = specs;
            payload["tool_choice"] = "auto";
        }

        var url = ResolveChatCompletionsUrl(_options.BaseUrl);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey.Trim());
        ApplyExtraHeaders(request, _options.Headers, _options.SessionHeaderName, sessionId);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AgentException($"模型服务请求超时（{_options.TimeoutSeconds} 秒）");
        }
        catch (HttpRequestException ex)
        {
            throw new AgentException($"无法连接模型服务：{ex.Message}", inner: ex);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var detail = Snippet(text, 700);
                if ((response.StatusCode == System.Net.HttpStatusCode.BadRequest ||
                     response.StatusCode == System.Net.HttpStatusCode.RequestEntityTooLarge) &&
                    LooksLikeContextLengthError(text))
                {
                    throw new AgentException(
                        "模型上下文长度不足：当前系统提示词、工具定义和对话历史超过模型可用的上下文。" +
                        "本地 Ollama 请设置环境变量 OLLAMA_CONTEXT_LENGTH=32768（或更大的 num_ctx）后重启 Ollama，" +
                        $"或在 Modelfile 中设置 PARAMETER num_ctx 32768 并创建新模型；也可以在页面清空对话后重试。服务返回：{detail}",
                        (int)response.StatusCode);
                }
                throw new AgentException(
                    $"模型服务返回 {(int)response.StatusCode}：{detail}", (int)response.StatusCode);
            }
            try
            {
                return ParseCompletion(text);
            }
            catch (AgentException)
            {
                throw;
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
            {
                throw new AgentException($"无法解析模型服务响应：{ex.Message}", inner: ex);
            }
        }
    }

    /// <summary>
    /// Resolves the OpenAI-compatible chat-completions endpoint. A provider base URL normally
    /// ends with <c>/v1</c>; a bare root URL (for example Ollama at
    /// <c>http://127.0.0.1:11434</c>) gets <c>/v1</c> inserted so it does not hit the wrong
    /// <c>/chat/completions</c> route (Ollama's OpenAI endpoint is <c>/v1/chat/completions</c>).
    /// A URL that already names <c>/chat/completions</c> is used as-is.
    /// </summary>
    public static string ResolveChatCompletionsUrl(string? baseUrl)
    {
        var url = (baseUrl ?? "").Trim().TrimEnd('/');
        if (url.Length == 0) return "";
        if (url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return url;
        if (url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return url + "/chat/completions";
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            string.IsNullOrEmpty(uri.AbsolutePath.Trim('/')))
            return url + "/v1/chat/completions";
        return url + "/chat/completions";
    }

    /// <summary>
    /// Adds configured custom headers first, then the session header (so the per-conversation
    /// session id wins over a static header of the same name). Header values are validated to
    /// prevent HTTP header/request splitting.
    /// </summary>
    private static void ApplyExtraHeaders(HttpRequestMessage request,
        IReadOnlyDictionary<string, string>? headers, string? sessionHeaderName, string? sessionId)
    {
        if (headers is not null)
        {
            foreach (var pair in headers)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                SetHeader(request, pair.Key.Trim(), pair.Value ?? "");
            }
        }

        var headerName = (sessionHeaderName ?? "").Trim();
        if (headerName.Length > 0 && !string.IsNullOrWhiteSpace(sessionId))
            SetHeader(request, headerName, sessionId!.Trim());
    }

    private static void SetHeader(HttpRequestMessage request, string name, string value)
    {
        if (!IsValidHeaderName(name)) throw new AgentException($"自定义请求头名称不合法：{name}");
        if (value.Contains('\r') || value.Contains('\n') || value.Length > 8192)
            throw new AgentException($"请求头「{name}」的值不合法");

        request.Headers.Remove(name);
        if (request.Headers.TryAddWithoutValidation(name, value)) return;
        if (request.Content is not null)
        {
            request.Content.Headers.Remove(name);
            if (request.Content.Headers.TryAddWithoutValidation(name, value)) return;
        }
        throw new AgentException($"无法设置请求头：{name}");
    }

    private static bool IsValidHeaderName(string name)
    {
        if (name.Length is 0 or > 128) return false;
        foreach (var ch in name)
        {
            if (ch <= 32 || ch >= 127) return false;
            if ("()<>@,;:\\\"/[]?={}".IndexOf(ch) >= 0) return false;
        }
        return true;
    }

    private static JsonArray BuildMessages(IReadOnlyList<AgentChatMessage> messages)
    {
        var array = new JsonArray();
        foreach (var message in messages)
        {
            var obj = new JsonObject
            {
                ["role"] = message.Role
            };
            if (message.ImageDataUrls is { Count: > 0 })
            {
                // Multimodal content: a text part plus one image_url part per data URL.
                var parts = new JsonArray();
                if (!string.IsNullOrWhiteSpace(message.Content))
                    parts.Add(new JsonObject { ["type"] = "text", ["text"] = message.Content });
                foreach (var dataUrl in message.ImageDataUrls)
                {
                    if (string.IsNullOrWhiteSpace(dataUrl)) continue;
                    parts.Add(new JsonObject
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new JsonObject { ["url"] = dataUrl }
                    });
                }
                obj["content"] = parts;
            }
            else
            {
                obj["content"] = message.Content;
            }
            if (message.ToolCalls is { Count: > 0 })
            {
                var calls = new JsonArray();
                foreach (var call in message.ToolCalls)
                {
                    calls.Add(new JsonObject
                    {
                        ["id"] = call.Id,
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = call.Name,
                            ["arguments"] = call.Arguments
                        }
                    });
                }
                obj["tool_calls"] = calls;
            }
            if (!string.IsNullOrWhiteSpace(message.ToolCallId)) obj["tool_call_id"] = message.ToolCallId;
            if (!string.IsNullOrWhiteSpace(message.Name)) obj["name"] = message.Name;
            array.Add(obj);
        }
        return array;
    }

    private static AgentCompletion ParseCompletion(string text)
    {
        var root = JsonNode.Parse(text) as JsonObject
                   ?? throw new AgentException("模型服务返回了空响应");
        if (root["error"] is JsonNode error)
        {
            var errorMessage = error["message"]?.GetValue<string>() ?? error.ToJsonString();
            throw new AgentException($"模型服务返回错误：{Snippet(errorMessage, 600)}");
        }
        if (root["choices"] is not JsonArray choices || choices.Count == 0 || choices[0] is not JsonObject choice)
            throw new AgentException("模型服务响应里没有 choices");

        var message = choice["message"] as JsonObject ?? throw new AgentException("模型服务响应里没有 message");
        var completion = new AgentCompletion
        {
            Content = ReadContent(message["content"]),
            FinishReason = choice["finish_reason"] is JsonValue finish && finish.TryGetValue<string>(out var reason)
                ? reason
                : ""
        };
        if (root["usage"] is JsonObject usage)
        {
            var promptTokens = ReadUsageInt(usage["prompt_tokens"]);
            var completionTokens = ReadUsageInt(usage["completion_tokens"]);
            var totalTokens = ReadUsageInt(usage["total_tokens"]);
            if (totalTokens <= 0) totalTokens = promptTokens + completionTokens;
            completion.Usage = new AgentUsage
            {
                PromptTokens = promptTokens,
                CompletionTokens = completionTokens,
                TotalTokens = totalTokens
            };
        }

        if (message["tool_calls"] is JsonArray calls)
        {
            var index = 0;
            foreach (var item in calls)
            {
                if (item is not JsonObject call) continue;
                var function = call["function"] as JsonObject;
                var name = function?["name"]?.GetValue<string>() ?? "";
                if (name.Length == 0) continue;
                var rawArgs = function?["arguments"];
                var arguments = rawArgs is JsonValue value && value.TryGetValue<string>(out var argText)
                    ? argText
                    : rawArgs?.ToJsonString() ?? "{}";
                completion.ToolCalls.Add(new AgentToolCall
                {
                    Id = call["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var id) && id.Length > 0
                        ? id
                        : "call_" + (++index) + "_" + Guid.NewGuid().ToString("N")[..6],
                    Name = name,
                    Arguments = string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments
                });
            }
        }
        return completion;
    }

    private static int ReadUsageInt(JsonNode? node)
    {
        if (node is not JsonValue value) return 0;
        if (value.TryGetValue<int>(out var number)) return Math.Max(0, number);
        if (value.TryGetValue<long>(out var wide)) return (int)Math.Clamp(wide, 0, int.MaxValue);
        if (value.TryGetValue<double>(out var real)) return (int)Math.Clamp(real, 0, int.MaxValue);
        return 0;
    }

    private static string? ReadContent(JsonNode? content)
    {
        if (content is null) return null;
        if (content is JsonValue value && value.TryGetValue<string>(out var text)) return text;
        if (content is JsonArray parts)
        {
            var builder = new StringBuilder();
            foreach (var part in parts)
            {
                if (part is JsonValue partValue && partValue.TryGetValue<string>(out var partText))
                {
                    builder.Append(partText);
                }
                else if (part is JsonObject partObject)
                {
                    var textNode = partObject["text"];
                    if (textNode is JsonValue textValue && textValue.TryGetValue<string>(out var chunk))
                        builder.Append(chunk);
                }
            }
            return builder.ToString();
        }
        return content.ToJsonString();
    }

    private static bool LooksLikeContextLengthError(string? text)
    {
        var value = (text ?? "").ToLowerInvariant();
        return value.Contains("context length") ||
               value.Contains("context_length") ||
               value.Contains("context window") ||
               value.Contains("context window exceeded") ||
               value.Contains("too many tokens") ||
               value.Contains("prompt is too long") ||
               value.Contains("maximum context") ||
               value.Contains("max context") ||
               value.Contains("n_ctx") ||
               value.Contains("num_ctx");
    }

    private static string Snippet(string? text, int max)
    {
        var single = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (single.Length == 0) return "（空响应）";
        return single.Length <= max ? single : single[..max] + "…";
    }
}
