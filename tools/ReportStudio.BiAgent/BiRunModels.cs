using ReportStudio.BiAgent;

namespace ReportStudio.BiAgent;

public sealed class BiEventRecord
{
    public long Seq { get; set; }
    public string Type { get; set; } = "";
    public object? Data { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
}

public sealed class BiStatusEvent
{
    public string Status { get; set; } = "";
}

public sealed class BiCheckpointEvent
{
    public ReportPlan Plan { get; set; } = new();
    public string Message { get; set; } = "";
}

public sealed class BiReplyEvent
{
    public string Reply { get; set; } = "";
    public bool Truncated { get; set; }
    public int ModelCalls { get; set; }
    public long ElapsedMs { get; set; }
}

public sealed class BiErrorEvent
{
    public string Message { get; set; } = "";
}

public sealed class BiRunStartRequest
{
    public string Prompt { get; set; } = "";
    public string? SessionId { get; set; }
    public string? Autonomy { get; set; }
    public List<string>? Formats { get; set; }
}

public sealed class BiSettingsView
{
    public string Workspace { get; set; } = "";
    public string Model { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public bool ApiKeyConfigured { get; set; }
    public string EmbeddingModel { get; set; } = "";
    public string EmbeddingBaseUrl { get; set; } = "";
    public bool EmbeddingApiKeyConfigured { get; set; }
    public string Autonomy { get; set; } = BiAutonomy.Auto;
    public List<string> Formats { get; set; } = new();
    public int MaxSteps { get; set; }
    public int MaxToolResultChars { get; set; }
    public double Temperature { get; set; }
    public int TimeoutSeconds { get; set; }
    public string Language { get; set; } = "zh-CN";
    public string Instructions { get; set; } = "";
    public bool Configured { get; set; }
    public bool EmbeddingConfigured { get; set; }
}

public sealed class BiSettingsUpdate
{
    public string? Model { get; set; }
    public string? BaseUrl { get; set; }
    /// <summary>Non-empty replaces the key; null / empty keeps the stored key.</summary>
    public string? ApiKey { get; set; }
    public bool? ClearApiKey { get; set; }
    public string? EmbeddingModel { get; set; }
    public string? EmbeddingBaseUrl { get; set; }
    public string? EmbeddingApiKey { get; set; }
    public bool? ClearEmbeddingApiKey { get; set; }
    public string? Autonomy { get; set; }
    public List<string>? Formats { get; set; }
    public int? MaxSteps { get; set; }
    public int? MaxToolResultChars { get; set; }
    public double? Temperature { get; set; }
    public int? TimeoutSeconds { get; set; }
    public string? Language { get; set; }
    public string? Instructions { get; set; }
}

public sealed class BiConnectionInput
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Type { get; set; }
    public string? ConnectionString { get; set; }
    public string? FilePath { get; set; }
    public string? Project { get; set; }
    public string? Description { get; set; }
}

public sealed class BiConnectionView
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string Project { get; set; } = "";
    public string? Description { get; set; }
    public string FilePath { get; set; } = "";
    public bool HasConnectionString { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class BiConnectionTestResult
{
    public bool Ok { get; set; }
    public string? Message { get; set; }
    public string? Version { get; set; }
}

public sealed class BiKnowledgeView
{
    public KnowledgeStatus Status { get; set; } = new();
    public List<KnowledgeDocumentInfo> Documents { get; set; } = new();
}

/// <summary>One uploaded knowledge document (multipart/form-data field <c>files</c>).</summary>
public sealed class BiKnowledgeUpload
{
    public string Name { get; set; } = "";
    public byte[] Content { get; set; } = Array.Empty<byte>();
}

public sealed class BiKnowledgeAddResult
{
    public List<string> Added { get; set; } = new();
    public int Count { get; set; }
    public List<string> Skipped { get; set; } = new();
}
