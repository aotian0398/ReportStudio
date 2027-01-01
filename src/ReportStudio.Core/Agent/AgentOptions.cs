namespace ReportStudio.Agent;

/// <summary>
/// Configuration for the optional AI assistant layer (<c>Agent</c> section / <c>Agent__*</c>
/// environment variables). The assistant is a thin tool-calling layer on top of the existing
/// deterministic engines: it never computes numbers itself and all tools run in the caller's
/// tenant + row-security scope.
/// </summary>
public sealed class AgentOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>OpenAI-compatible base URL (e.g. https://api.openai.com/v1 or a local Ollama/vLLM server).</summary>
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";

    /// <summary>Bearer key for the provider. Optional for local providers that do not require one.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>Model id; empty means the assistant is not configured.</summary>
    public string Model { get; set; } = "";

    /// <summary>Maximum model calls (tool rounds) per user turn.</summary>
    public int MaxSteps { get; set; } = 6;

    /// <summary>How many planner/reviewer revision rounds a deep workflow may run (0-2).</summary>
    public int WorkflowMaxRevisions { get; set; } = 1;

    /// <summary>Per-request timeout for one model call.</summary>
    public int TimeoutSeconds { get; set; } = 90;

    /// <summary>Optional max output tokens (0 = provider default).</summary>
    public int MaxTokens { get; set; } = 0;

    /// <summary>Sampling temperature; negative omits the parameter.</summary>
    public double Temperature { get; set; } = 0.2;

    /// <summary>
    /// Optional OpenAI-compatible <c>reasoning_effort</c> value. Set <c>none</c> for local Ollama
    /// thinking models such as qwen3.5 to skip long reasoning output and speed up CPU inference;
    /// empty omits the field. Other values (low / medium / high) depend on the provider.
    /// </summary>
    public string ReasoningEffort { get; set; } = "";

    /// <summary>How many previous user/assistant turns are sent back as context.</summary>
    public int MaxHistoryMessages { get; set; } = 12;

    /// <summary>Maximum characters kept from one tool result sent back to the model (0 = unlimited).</summary>
    public int MaxToolResultChars { get; set; } = 6000;

    /// <summary>Maximum total characters of past conversation history sent per turn (0 = unlimited).</summary>
    public int MaxHistoryChars { get; set; } = 12000;

    /// <summary>
    /// How many user/assistant turns are kept in the per-account saved conversation history
    /// (shown when the page is opened again). 0 disables history persistence.
    /// </summary>
    public int MaxStoredTurns { get; set; } = 20;

    /// <summary>
    /// Whether the assistant outputs the raw SQL it runs: the query result card's SQL block,
    /// the run_query step trace and archived history. Set false to hide internal SQL from users;
    /// the query still executes normally and the prompt tells the model not to paste SQL.
    /// </summary>
    public bool OutputSql { get; set; } = true;

    /// <summary>Extra workspace-specific instructions appended to the system prompt.</summary>
    public string Instructions { get; set; } = "";

    /// <summary>
    /// Extra HTTP headers sent with every model request (for gateways, routing tags, etc.).
    /// Configure in appsettings as <c>Agent:Headers</c> or with environment variables such as
    /// <c>Agent__Headers__X-Custom-Header</c>. Values must not contain CR/LF.
    /// </summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Header that carries the per-conversation session id. The default is
    /// <c>x-opencode-session</c> as required by OpenCode Go; set to another name for other
    /// gateways, or to an empty string to disable session headers entirely.
    /// </summary>
    public string SessionHeaderName { get; set; } = "x-opencode-session";

    /// <summary>
    /// Optional separate model for reading reference images (dashboard screenshots / Figma
    /// exports). Empty fields inherit the main chat model / base URL / key, so a vision-capable
    /// chat model works out of the box; point Model/BaseUrl/ApiKey elsewhere when the chat model
    /// is text-only.
    /// </summary>
    public AgentVisionOptions Vision { get; set; } = new();

    public bool IsConfigured =>
        Enabled && !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(Model);

    public string EffectiveVisionBaseUrl =>
        !string.IsNullOrWhiteSpace(Vision.BaseUrl) ? Vision.BaseUrl.Trim() : (BaseUrl ?? "").Trim();

    public string EffectiveVisionModel =>
        !string.IsNullOrWhiteSpace(Vision.Model) ? Vision.Model.Trim() : (Model ?? "").Trim();

    public string EffectiveVisionApiKey =>
        !string.IsNullOrWhiteSpace(Vision.ApiKey) ? Vision.ApiKey : ApiKey;

    public int EffectiveVisionTimeoutSeconds =>
        Math.Clamp(Vision.TimeoutSeconds <= 0 ? TimeoutSeconds : Vision.TimeoutSeconds, 10, 600);

    public bool IsVisionConfigured =>
        Enabled && Vision.Enabled && !string.IsNullOrWhiteSpace(EffectiveVisionBaseUrl) &&
        !string.IsNullOrWhiteSpace(EffectiveVisionModel);
}

public sealed class AgentVisionOptions
{
    public bool Enabled { get; set; } = true;
    /// <summary>Empty inherits Agent:BaseUrl.</summary>
    public string BaseUrl { get; set; } = "";
    /// <summary>Empty inherits Agent:ApiKey.</summary>
    public string ApiKey { get; set; } = "";
    /// <summary>Empty inherits Agent:Model (only useful when that model accepts images).</summary>
    public string Model { get; set; } = "";
    /// <summary>Per-request timeout for the vision call (0 inherits Agent:TimeoutSeconds).</summary>
    public int TimeoutSeconds { get; set; } = 120;
    /// <summary>Largest accepted reference image in bytes.</summary>
    public int MaxImageBytes { get; set; } = 8 * 1024 * 1024;
}
