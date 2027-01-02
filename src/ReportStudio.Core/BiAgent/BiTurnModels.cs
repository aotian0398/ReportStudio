namespace ReportStudio.BiAgent;

public static class BiRunStatus
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string AwaitingConfirmation = "awaiting_confirmation";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";

    public static bool IsTerminal(string? status) =>
        status is Succeeded or Failed or Cancelled;
}

public sealed class BiHistoryMessage
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
}

public sealed class BiPlanDecision
{
    public bool Approved { get; set; }
    public string? Feedback { get; set; }
}

public sealed class BiAgentStep
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "ok";
    public string? Summary { get; set; }
    public string? Arguments { get; set; }
    public string? At { get; set; }
}

public sealed class BiAgentEvent
{
    /// <summary>status | step | plan | checkpoint | artifact | output | reply | error</summary>
    public string Type { get; set; } = "";
    public object? Data { get; set; }
}

/// <summary>One rendered report file (HTML / DOCX / PPTX / PDF) produced by a host renderer.</summary>
public sealed class RenderedFile
{
    public string Kind { get; set; } = "";
    public string Format { get; set; } = "";
    public string Name { get; set; } = "";
    public string AbsolutePath { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public long Size { get; set; }
}

/// <summary>Run record used by the local sidecar (file store) and its HTTP API.</summary>
public sealed class BiRunRecord
{
    public string Id { get; set; } = "";
    public string SessionId { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string Status { get; set; } = BiRunStatus.Queued;
    public string Autonomy { get; set; } = BiAutonomy.Auto;
    public List<string> Formats { get; set; } = new();
    public string Model { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public DateTime? FinishedAt { get; set; }
    public long ElapsedMs { get; set; }
    public int ModelCalls { get; set; }
    public bool Truncated { get; set; }
    public string Reply { get; set; } = "";
    public List<BiAgentStep> Steps { get; set; } = new();
    public ReportPlan? Plan { get; set; }
    public string? PlanFeedback { get; set; }
    public List<BiSavedArtifact> Artifacts { get; set; } = new();
    public List<RenderedFile> Outputs { get; set; } = new();
    public string? Error { get; set; }
    /// <summary>Workspace-relative output folder, e.g. <c>output/run_20260101_101010_ab12</c>.</summary>
    public string OutputDir { get; set; } = "";
}

public sealed class BiSessionMessage
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
    public string? RunId { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
}

public sealed class BiSession
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public List<BiSessionMessage> Messages { get; set; } = new();
    public List<string> RunIds { get; set; } = new();
}

/// <summary>An artifact (definition / template draft) that a host persisted on behalf of the agent.</summary>
public sealed class BiSavedArtifact
{
    /// <summary>metric | table | datasource | dashboard | schedule | alert | template</summary>
    public string Kind { get; set; } = "";
    /// <summary>saved | failed</summary>
    public string Action { get; set; } = "saved";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Message { get; set; }
}

/// <summary>
/// Raised by a confirm-plan waiter when the run must park (release its worker lease) and wait for
/// the user's decision to be recorded and the run re-queued. The turn engine lets it propagate.
/// </summary>
public sealed class BiAgentAwaitingConfirmationException : Exception
{
}

/// <summary>Payload of a "status" event; serialized camelCase (<c>{ "status": "running" }</c>).</summary>
public sealed record BiStatusPayload(string Status);

/// <summary>Payload of a "checkpoint" event shown while a confirm-plan run waits for the user.</summary>
public sealed record BiCheckpointPayload(ReportPlan Plan, string Message);

/// <summary>A tool call that needs an explicit human decision before it may execute.</summary>
public sealed class BiToolApprovalRequest
{
    public string RunId { get; init; } = "";
    public string SessionId { get; init; } = "";
    public string ToolName { get; init; } = "";
    public string ToolTitle { get; init; } = "";
    public string ArgumentsJson { get; init; } = "{}";
    public string Reason { get; init; } = "";
}

public sealed class BiToolApprovalDecision
{
    public bool Approved { get; set; }
    public string? Feedback { get; set; }
}

/// <summary>
/// Raised by an approval callback when the run must park (release its worker lease) and wait for
/// the user's decision to be recorded and the run re-queued. The turn engine lets it propagate.
/// </summary>
public sealed class BiAgentToolApprovalPendingException : Exception
{
}

/// <summary>Host-neutral turn settings shared by the local sidecar and the enterprise server.</summary>
public sealed class BiAgentTurnOptions
{
    public string RunId { get; init; } = "";
    public string SessionId { get; init; } = "";
    public string Prompt { get; init; } = "";
    public string Autonomy { get; init; } = BiAutonomy.Auto;
    public int MaxSteps { get; init; } = 28;
    public int MaxToolResultChars { get; init; } = 10_000;
    /// <summary>Optional token budget for this turn (0 = unlimited). When reached the turn stops before running more tools.</summary>
    public int MaxTotalTokens { get; init; }
    public IReadOnlyList<BiHistoryMessage> History { get; init; } = Array.Empty<BiHistoryMessage>();
    public Func<ReportPlan, CancellationToken, Task<BiPlanDecision>>? ConfirmPlan { get; init; }
    /// <summary>Resolves a tool call that the authorizer marked as requiring approval.</summary>
    public Func<BiToolApprovalRequest, CancellationToken, Task<BiToolApprovalDecision>>? RequestToolApproval { get; init; }
    /// <summary>Lets a host pre-seed the plan gate (e.g. resuming an approved plan after confirmation).</summary>
    public Action<BiAgentPlanFlow>? ConfigurePlan { get; init; }
    public Action<string, object?>? Emit { get; init; }
    public Action<BiAgentStep>? OnStep { get; init; }
    public Action<ReportPlan>? OnPlan { get; init; }
    public Action<BiSavedArtifact>? OnArtifact { get; init; }
}

public sealed class BiAgentTurnOutcome
{
    public string Reply { get; set; } = "";
    public ReportPlan? Plan { get; set; }
    public List<BiAgentStep> Steps { get; set; } = new();
    public List<BiSavedArtifact> Artifacts { get; set; } = new();
    public bool Truncated { get; set; }
    public int ModelCalls { get; set; }
    public long ElapsedMs { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int TotalTokens { get; set; }
    public bool TokenBudgetExceeded { get; set; }
}
