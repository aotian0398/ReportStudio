using System.Text.Json;

namespace ReportStudio.Agent;

/// <summary>
/// A function exposed to the model. Title is a Chinese source string for the UI activity trace;
/// Description and ParametersJson are written for the LLM.
/// </summary>
public sealed class AgentTool
{
    public required string Name { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public string ParametersJson { get; init; } = "{\"type\":\"object\",\"properties\":{}}";
    public required Func<JsonElement, CancellationToken, Task<AgentToolResult>> Execute { get; init; }

    public AgentToolSpec ToSpec() => new()
    {
        Name = Name,
        Description = Description,
        ParametersJson = ParametersJson
    };
}
