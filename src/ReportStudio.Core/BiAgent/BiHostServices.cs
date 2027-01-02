using ReportStudio.Agent;

namespace ReportStudio.BiAgent;

/// <summary>Identity on whose behalf the host acts. The desktop/local edition always uses <see cref="Local"/>.</summary>
public sealed record BiPrincipal
{
    public string Id { get; init; } = "local";
    public string Name { get; init; } = "本地用户";
    public string? TenantId { get; init; }
    public IReadOnlyList<string> Roles { get; init; } = Array.Empty<string>();

    public static BiPrincipal Local { get; } = new();
}

/// <summary>Resolves the current caller. Enterprise hosts replace this with a per-request (tenant/user) accessor.</summary>
public interface IBiPrincipalAccessor
{
    BiPrincipal Current { get; }
}

public sealed class LocalBiPrincipalAccessor : IBiPrincipalAccessor
{
    public static LocalBiPrincipalAccessor Instance { get; } = new();
    public BiPrincipal Current => BiPrincipal.Local;
}

/// <summary>One audit record. Detail must never contain credentials or API keys.</summary>
public sealed record BiAuditEvent
{
    public DateTime At { get; init; } = DateTime.Now;
    public string Action { get; init; } = "";
    public string ActorId { get; init; } = "";
    public string ActorName { get; init; } = "";
    public string? TenantId { get; init; }
    public string TargetType { get; init; } = "";
    public string TargetId { get; init; } = "";
    public string Outcome { get; init; } = "ok";
    public IReadOnlyDictionary<string, object?>? Detail { get; init; }
}

/// <summary>Audit sink. Local edition discards records; the enterprise host persists them.</summary>
public interface IBiAuditSink
{
    void Record(BiAuditEvent entry);
}

public sealed class NullBiAuditSink : IBiAuditSink
{
    public static NullBiAuditSink Instance { get; } = new();
    public void Record(BiAuditEvent entry) { }
}

/// <summary>Persistence of run records. Local stores JSON files under <c>state/runs</c>.</summary>
public interface IBiRunStore
{
    IReadOnlyList<BiRunRecord> Load();
    void Save(BiRunRecord record);
}

/// <summary>Persistence of chat sessions. Local stores <c>state/sessions.json</c>.</summary>
public interface IBiSessionStore
{
    IReadOnlyList<BiSession> Load();
    void Save(IReadOnlyList<BiSession> sessions);
}

/// <summary>Snapshot passed to a tool authorizer before a tool runs.</summary>
public sealed class BiToolAuthorizationContext
{
    public string RunId { get; init; } = "";
    public string? SessionId { get; init; }
    public string Autonomy { get; init; } = BiAutonomy.Auto;
    public bool PlanSubmitted { get; init; }
    public bool PlanApproved { get; init; }
    public ReportPlan? Plan { get; init; }
}

public sealed record BiToolDecision(bool Allowed, string? Reason = null, bool RequiresApproval = false)
{
    public static BiToolDecision Allow { get; } = new(true);
    public static BiToolDecision Deny(string? reason = null) => new(false, reason);
    public static BiToolDecision NeedsApproval(string? reason = null) => new(false, reason, RequiresApproval: true);
}

/// <summary>
/// Policy checkpoint called before every tool invocation. The local edition allows everything; the
/// enterprise host can deny tools by role / plan state or route write tools through approval.
/// </summary>
public interface IBiToolAuthorizer
{
    Task<BiToolDecision> AuthorizeAsync(BiToolAuthorizationContext context, AgentTool tool,
        CancellationToken cancellationToken = default);
}

public sealed class AllowAllBiToolAuthorizer : IBiToolAuthorizer
{
    public static AllowAllBiToolAuthorizer Instance { get; } = new();

    public Task<BiToolDecision> AuthorizeAsync(BiToolAuthorizationContext context, AgentTool tool,
        CancellationToken cancellationToken = default) => Task.FromResult(BiToolDecision.Allow);
}

/// <summary>Optional collaborators injected into <see cref="BiAgentHost"/>; defaults keep local file behavior.</summary>
public sealed class BiHostServices
{
    public IBiRunStore? Runs { get; init; }
    public IBiSessionStore? Sessions { get; init; }
    public IBiAuditSink? Audit { get; init; }
    public IBiPrincipalAccessor? Principal { get; init; }
    public IBiToolAuthorizer? ToolAuthorizer { get; init; }
}
