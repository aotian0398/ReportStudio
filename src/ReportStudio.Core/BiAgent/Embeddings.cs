using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace ReportStudio.BiAgent;

/// <summary>OpenAI-compatible embeddings endpoint used by the vector knowledge base.</summary>
public interface IEmbeddingClient
{
    string Model { get; }

    Task<float[][]> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken = default);
}

public sealed class OpenAiCompatibleEmbeddingClient : IEmbeddingClient
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _apiKey;
    private readonly int _timeoutSeconds;

    public OpenAiCompatibleEmbeddingClient(HttpClient http, string baseUrl, string? apiKey, string model,
        int timeoutSeconds = 120)
    {
        _http = http;
        _baseUrl = baseUrl ?? "";
        _apiKey = apiKey ?? "";
        Model = (model ?? "").Trim();
        _timeoutSeconds = Math.Clamp(timeoutSeconds, 10, 600);
    }

    public string Model { get; }

    public async Task<float[][]> EmbedAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken = default)
    {
        if (inputs.Count == 0) return Array.Empty<float[]>();
        var payload = new JsonObject
        {
            ["model"] = Model,
            ["input"] = new JsonArray(inputs.Select(input => (JsonNode?)JsonValue.Create(input ?? "")).ToArray())
        };
        var url = ResolveEmbeddingsUrl(_baseUrl);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(_apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey.Trim());

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException($"Embedding 服务请求超时（{_timeoutSeconds} 秒）");
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException($"无法连接 Embedding 服务：{ex.Message}", ex);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"Embedding 服务返回 {(int)response.StatusCode}：{Snippet(text, 500)}");
            try
            {
                return Parse(text, inputs.Count);
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException or InvalidOperationException)
            {
                throw new InvalidOperationException($"无法解析 Embedding 服务响应：{ex.Message}", ex);
            }
        }
    }

    /// <summary>
    /// Resolves the embeddings endpoint with the same conventions as
    /// <see cref="ReportStudio.Agent.OpenAiCompatibleChatClient"/>: a base URL ending in /v1 gets
    /// /embeddings appended, a bare host gets /v1/embeddings, and a URL ending in
    /// /chat/completions is rewritten to /embeddings.
    /// </summary>
    public static string ResolveEmbeddingsUrl(string? baseUrl)
    {
        var url = (baseUrl ?? "").Trim().TrimEnd('/');
        if (url.Length == 0) return "";
        if (url.EndsWith("/embeddings", StringComparison.OrdinalIgnoreCase)) return url;
        if (url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            return url[..^"/chat/completions".Length] + "/embeddings";
        if (url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return url + "/embeddings";
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            string.IsNullOrEmpty(uri.AbsolutePath.Trim('/')))
            return url + "/v1/embeddings";
        return url + "/embeddings";
    }

    private static float[][] Parse(string text, int expected)
    {
        var root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidOperationException("响应不是 JSON 对象");
        if (root["error"] is JsonNode error)
        {
            var message = error is JsonObject errorObject
                ? errorObject["message"]?.GetValue<string>() ?? error.ToJsonString()
                : error.ToJsonString();
            throw new InvalidOperationException($"Embedding 服务返回错误：{Snippet(message, 400)}");
        }
        if (root["data"] is not JsonArray data || data.Count == 0)
            throw new InvalidOperationException("响应里没有 data[].embedding");

        var ordered = new List<(int Index, float[] Vector)>();
        var position = 0;
        foreach (var item in data)
        {
            if (item is not JsonObject entry) { position++; continue; }
            if (entry["embedding"] is not JsonArray values) { position++; continue; }
            var vector = new float[values.Count];
            for (var i = 0; i < values.Count; i++)
                vector[i] = values[i]!.GetValue<float>();
            var index = entry["index"] is JsonValue indexValue && indexValue.TryGetValue<int>(out var parsed)
                ? parsed
                : position;
            ordered.Add((index, vector));
            position++;
        }
        ordered.Sort((left, right) => left.Index.CompareTo(right.Index));
        if (ordered.Count == 0) throw new InvalidOperationException("响应里没有可用的向量");
        if (ordered.Count != expected)
            throw new InvalidOperationException($"期望 {expected} 个向量，服务返回 {ordered.Count} 个");
        return ordered.Select(item => item.Vector).ToArray();
    }

    private static string Snippet(string? text, int max)
    {
        var single = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (single.Length == 0) return "（空响应）";
        return single.Length <= max ? single : single[..max] + "…";
    }
}
