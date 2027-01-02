using System.Text.Json;
using System.Text.Json.Serialization;
using ReportStudio.Agent;

namespace ReportStudio.BiAgent;

/// <summary>Argument readers and compact JSON helpers shared by the standalone agent tools.</summary>
public static class ToolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string ToJson(object? value) => JsonSerializer.Serialize(value, Options);

    public static AgentToolResult Ok(object payload, string? summary = null) => new()
    {
        Ok = true,
        Content = ToJson(payload),
        Summary = summary
    };

    public static AgentToolResult Error(string message) => new()
    {
        Ok = false,
        Content = ToJson(new { error = message }),
        Summary = message.Length > 120 ? message[..120] : message
    };

    public static string? Str(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => null
        };
    }

    public static int? Int(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    public static bool? Bool(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
        if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    public static Dictionary<string, string> StringMap(JsonElement args, string name)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value)) return result;
        if (value.ValueKind != JsonValueKind.Object) return result;
        foreach (var property in value.EnumerateObject())
        {
            result[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString() ?? "",
                JsonValueKind.Null or JsonValueKind.Undefined => "",
                _ => property.Value.GetRawText()
            };
        }
        return result;
    }

    public static List<string> StringList(JsonElement args, string name)
    {
        var result = new List<string>();
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value)) return result;
        if (value.ValueKind == JsonValueKind.String)
        {
            var single = value.GetString();
            if (!string.IsNullOrWhiteSpace(single)) result.Add(single.Trim());
            return result;
        }
        if (value.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                result.Add(item.GetString()!.Trim());
        }
        return result;
    }

    /// <summary>Short single-line preview of tool arguments for trace / history.</summary>
    public static string Preview(JsonElement args, int max = 500)
    {
        var text = args.ValueKind == JsonValueKind.Undefined ? "{}" : args.GetRawText();
        text = text.Replace("\r", " ").Replace("\n", " ");
        return text.Length <= max ? text : text[..max] + "…";
    }
}
