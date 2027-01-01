using ReportStudio.Storage;

namespace ReportStudio.Agent;

/// <summary>One user or assistant message kept in the per-account AI conversation history.</summary>
public sealed class AgentConversationMessage
{
    /// <summary>user | assistant</summary>
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
    /// <summary>Tool trace of an assistant turn (reloaded for the collapsible activity view).</summary>
    public List<AgentStep>? Steps { get; set; }
    /// <summary>Draft/result cards of an assistant turn.</summary>
    public List<AgentArtifact>? Artifacts { get; set; }
    /// <summary>Planner/Reviewer trace when the turn ran in deep workflow mode.</summary>
    public AgentWorkflowTrace? Workflow { get; set; }
    public bool Truncated { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// The current AI conversation of one platform account inside one tenant. Turns are kept as
/// user + assistant pairs; <see cref="MaxStoredTurns"/> caps how many recent pairs are retained.
/// </summary>
public sealed class AgentConversation
{
    public string SessionId { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public List<AgentConversationMessage> Messages { get; set; } = new();

    /// <summary>Appends one exchange and drops older turns beyond <paramref name="maxTurns"/>.</summary>
    public void AppendTurn(string prompt, AgentTurnResult result, int maxTurns, AgentWorkflowTrace? workflow = null)
    {
        var now = DateTime.Now;
        Messages.Add(new AgentConversationMessage { Role = "user", Content = prompt, CreatedAt = now });
        Messages.Add(new AgentConversationMessage
        {
            Role = "assistant",
            Content = result.Reply,
            Steps = result.Steps,
            Artifacts = result.Artifacts,
            Workflow = workflow,
            Truncated = result.Truncated,
            CreatedAt = now
        });
        UpdatedAt = now;
        Trim(maxTurns);
    }

    /// <summary>Keeps only the newest <paramref name="maxTurns"/> user/assistant pairs (0 clears).</summary>
    public void Trim(int maxTurns)
    {
        var limit = Math.Clamp(maxTurns, 0, 200) * 2;
        if (limit == 0)
        {
            Messages.Clear();
            return;
        }
        if (Messages.Count <= limit) return;

        // Trim by complete turns where possible: never keep an orphan assistant reply at the start.
        var start = Messages.Count - limit;
        if (start < Messages.Count && string.Equals(Messages[start].Role, "assistant", StringComparison.OrdinalIgnoreCase))
            start++;
        Messages = Messages.Skip(start).ToList();
    }
}

/// <summary>Persistence for per-account AI conversation history (JSON files by default, PostgreSQL hosted).</summary>
public interface IAgentConversationStore
{
    AgentConversation? Load(string userId);

    void Save(string userId, AgentConversation conversation);

    void Delete(string userId);
}

/// <summary>
/// JSON-file history under the tenant data directory: <c>agent/history/{userId}.json</c>.
/// One current conversation per account and tenant; overwritten on each saved turn.
/// </summary>
public sealed class JsonAgentConversationStore : IAgentConversationStore
{
    private readonly string _directory;

    public JsonAgentConversationStore(string directory) => _directory = directory;

    public AgentConversation? Load(string userId) => Json.Read<AgentConversation>(PathFor(userId));

    public void Save(string userId, AgentConversation conversation)
    {
        Directory.CreateDirectory(_directory);
        Json.Write(PathFor(userId), conversation);
    }

    public void Delete(string userId)
    {
        try
        {
            var path = PathFor(userId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException) { /* keep the conversation for the next clear attempt */ }
        catch (UnauthorizedAccessException) { /* same */ }
    }

    private string PathFor(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId) ||
            userId.Any(ch => !(char.IsLetterOrDigit(ch) || ch is '_' or '-')))
            throw new ArgumentException($"非法的用户 ID：{userId}", nameof(userId));
        return Path.Combine(_directory, userId + ".json");
    }
}
