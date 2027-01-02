using System.Text.Json;
using System.Text.Json.Serialization;
using ReportStudio.Storage;

namespace ReportStudio.BiAgent;

/// <summary>How far a run proceeds without waiting for the user.</summary>
public static class BiAutonomy
{
    /// <summary>Plan is recorded for the trace, then execution continues immediately.</summary>
    public const string Auto = "auto";

    /// <summary>The run pauses after submitting the report plan and waits for confirmation / feedback.</summary>
    public const string ConfirmPlan = "confirm-plan";

    public static string Normalize(string? value)
    {
        var text = (value ?? "").Trim().ToLowerInvariant();
        return text is "confirm" or "confirm-plan" or "confirmplan" or "plan" or "approve" ? ConfirmPlan : Auto;
    }
}

/// <summary>Workspace configuration stored in <c>{workspace}/biagent.json</c>.</summary>
public sealed class BiConfig
{
    public const string FileName = "biagent.json";

    /// <summary>OpenAI-compatible chat model id; empty means not configured.</summary>
    public string Model { get; set; } = "";

    public string BaseUrl { get; set; } = "https://api.openai.com/v1";

    public string ApiKey { get; set; } = "";

    /// <summary>OpenAI-compatible embedding model for vector knowledge search; empty = keyword search only.</summary>
    public string EmbeddingModel { get; set; } = "";

    /// <summary>Empty inherits <see cref="BaseUrl"/>.</summary>
    public string EmbeddingBaseUrl { get; set; } = "";

    /// <summary>Empty inherits <see cref="ApiKey"/>.</summary>
    public string EmbeddingApiKey { get; set; } = "";

    /// <summary>auto | confirm-plan</summary>
    public string Autonomy { get; set; } = BiAutonomy.Auto;

    /// <summary>Default report formats requested from the agent.</summary>
    public List<string> Formats { get; set; } = new() { "html", "docx" };

    public int MaxSteps { get; set; } = 28;

    public int MaxToolResultChars { get; set; } = 10000;

    public double Temperature { get; set; } = 0.1;

    public int TimeoutSeconds { get; set; } = 180;

    public string Language { get; set; } = "zh-CN";

    /// <summary>Extra workspace instructions appended to the system prompt.</summary>
    public string Instructions { get; set; } = "";

    [JsonIgnore]
    public string EffectiveEmbeddingBaseUrl =>
        !string.IsNullOrWhiteSpace(EmbeddingBaseUrl) ? EmbeddingBaseUrl.Trim() : (BaseUrl ?? "").Trim();

    [JsonIgnore]
    public string EffectiveEmbeddingApiKey =>
        !string.IsNullOrWhiteSpace(EmbeddingApiKey) ? EmbeddingApiKey : (ApiKey ?? "");

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Model) && !string.IsNullOrWhiteSpace(BaseUrl);

    [JsonIgnore]
    public bool IsEmbeddingConfigured => !string.IsNullOrWhiteSpace(EmbeddingModel);

    public BiConfig Clone()
    {
        var json = JsonSerializer.Serialize(this, Json.Options);
        return JsonSerializer.Deserialize<BiConfig>(json, Json.Options) ?? new BiConfig();
    }

    public BiConfig Normalize()
    {
        Model = (Model ?? "").Trim();
        BaseUrl = string.IsNullOrWhiteSpace(BaseUrl) ? "https://api.openai.com/v1" : BaseUrl.Trim();
        ApiKey = (ApiKey ?? "").Trim();
        EmbeddingModel = (EmbeddingModel ?? "").Trim();
        EmbeddingBaseUrl = (EmbeddingBaseUrl ?? "").Trim();
        EmbeddingApiKey = (EmbeddingApiKey ?? "").Trim();
        Autonomy = BiAutonomy.Normalize(Autonomy);
        Formats = NormalizeFormats(Formats);
        MaxSteps = Math.Clamp(MaxSteps, 1, 60);
        MaxToolResultChars = Math.Clamp(MaxToolResultChars, 1000, 100_000);
        Temperature = Math.Clamp(double.IsNaN(Temperature) ? 0.1 : Temperature, 0, 2);
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, 10, 600);
        Language = string.IsNullOrWhiteSpace(Language) ? "zh-CN" : Language.Trim();
        Instructions = (Instructions ?? "").Trim();
        return this;
    }

    public static List<string> NormalizeFormats(IEnumerable<string>? formats)
    {
        var list = (formats ?? Enumerable.Empty<string>())
            .Select(item => (item ?? "").Trim().ToLowerInvariant())
            .Select(item => item == "word" ? "docx" : item == "htm" ? "html" : item)
            .Where(item => item is "html" or "docx" or "pdf" or "pptx")
            .Distinct()
            .ToList();
        return list.Count > 0 ? list : new List<string> { "html", "docx" };
    }

    /// <summary>Reads <c>biagent.json</c> when present, then applies environment overrides.</summary>
    public static BiConfig Load(string workspaceRoot)
    {
        var path = Path.Combine(workspaceRoot, FileName);
        BiConfig? config = null;
        try
        {
            if (File.Exists(path)) config = Json.Read<BiConfig>(path);
        }
        catch
        {
            // A malformed config falls back to defaults; the settings page can rewrite it.
        }
        config ??= new BiConfig();
        ApplyEnvironment(config);
        return config.Normalize();
    }

    public void Save(string workspaceRoot)
    {
        Normalize();
        Json.Write(Path.Combine(workspaceRoot, FileName), this);
    }

    private static void ApplyEnvironment(BiConfig config)
    {
        var model = FirstNonEmpty(Environment.GetEnvironmentVariable("BIAGENT_MODEL"),
            string.IsNullOrWhiteSpace(config.Model) ? Environment.GetEnvironmentVariable("Agent__Model") : null);
        if (model is not null) config.Model = model;

        var baseUrl = FirstNonEmpty(Environment.GetEnvironmentVariable("BIAGENT_BASE_URL"),
            string.IsNullOrWhiteSpace(config.BaseUrl) || config.BaseUrl == "https://api.openai.com/v1"
                ? Environment.GetEnvironmentVariable("Agent__BaseUrl")
                : null);
        if (baseUrl is not null) config.BaseUrl = baseUrl;

        var apiKey = FirstNonEmpty(Environment.GetEnvironmentVariable("BIAGENT_API_KEY"),
            string.IsNullOrWhiteSpace(config.ApiKey) ? Environment.GetEnvironmentVariable("Agent__ApiKey") : null);
        if (apiKey is not null) config.ApiKey = apiKey;

        var embeddingModel = Environment.GetEnvironmentVariable("BIAGENT_EMBEDDING_MODEL");
        if (!string.IsNullOrWhiteSpace(embeddingModel)) config.EmbeddingModel = embeddingModel.Trim();

        var embeddingBaseUrl = Environment.GetEnvironmentVariable("BIAGENT_EMBEDDING_BASE_URL");
        if (!string.IsNullOrWhiteSpace(embeddingBaseUrl)) config.EmbeddingBaseUrl = embeddingBaseUrl.Trim();

        var embeddingKey = Environment.GetEnvironmentVariable("BIAGENT_EMBEDDING_API_KEY");
        if (!string.IsNullOrWhiteSpace(embeddingKey)) config.EmbeddingApiKey = embeddingKey.Trim();

        var autonomy = Environment.GetEnvironmentVariable("BIAGENT_AUTONOMY");
        if (!string.IsNullOrWhiteSpace(autonomy)) config.Autonomy = BiAutonomy.Normalize(autonomy);
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
}
