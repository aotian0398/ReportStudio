using System.Text.Json.Nodes;

namespace ReportStudio.Agent;

/// <summary>
/// Helpers for hiding raw SQL from user-visible assistant output when <c>Agent:OutputSql</c> is
/// disabled. Query execution is unaffected; only the trace/result/history payloads are cleaned.
/// </summary>
public static class AgentSqlOutput
{
    /// <summary>Removes a top-level <c>sql</c> argument from a run_query tool call trace.</summary>
    public static JsonNode? RedactRunQueryArguments(string? toolName, JsonNode? arguments)
    {
        if (!string.Equals(toolName, "run_query", StringComparison.OrdinalIgnoreCase)) return arguments;
        if (arguments is JsonObject obj) RemoveSql(obj);
        return arguments;
    }

    public static void Redact(AgentTurnResult result)
    {
        foreach (var step in result.Steps) RedactStep(step);
        foreach (var artifact in result.Artifacts) RedactArtifact(artifact);
    }

    public static void Redact(AgentConversation conversation)
    {
        foreach (var message in conversation.Messages)
        {
            if (message.Steps is not null)
            {
                foreach (var step in message.Steps) RedactStep(step);
            }
            if (message.Artifacts is not null)
            {
                foreach (var artifact in message.Artifacts) RedactArtifact(artifact);
            }
        }
    }

    private static void RedactStep(AgentStep step)
    {
        if (!string.Equals(step.Name, "run_query", StringComparison.OrdinalIgnoreCase)) return;
        if (step.Arguments is JsonObject arguments) RemoveSql(arguments);
        if (step.Result is JsonObject result) RemoveSql(result);
    }

    private static void RedactArtifact(AgentArtifact artifact)
    {
        if (!string.Equals(artifact.Kind, "dataResult", StringComparison.OrdinalIgnoreCase)) return;
        if (artifact.Data is JsonObject data) RemoveSql(data);
    }

    private static void RemoveSql(JsonObject obj)
    {
        var keys = obj.Select(pair => pair.Key)
            .Where(key => string.Equals(key, "sql", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var key in keys) obj.Remove(key);
    }
}
