using System.Text;
using System.Text.Json.Nodes;

namespace ReportStudio.Storage.Persistence;

/// <summary>One saved snapshot of a definition (version history).</summary>
public sealed record DefinitionHistoryEntry(
    DefinitionKind Kind,
    string Id,
    int Version,
    DateTime SavedAt,
    string? Actor,
    string Action,
    JsonNode Body);

/// <summary>One field that changed between two saved documents.</summary>
public sealed record AuditChange(string Path, string? Before, string? After);

/// <summary>One entry of the tenant audit log (who changed what, with a field-level diff).</summary>
public sealed record AuditEntry(
    string Id,
    DateTime At,
    string? Actor,
    string? ActorRole,
    string Action,
    DefinitionKind? Kind,
    string? EntityId,
    string? EntityName,
    string? Project,
    IReadOnlyList<AuditChange> Changes);

/// <summary>
/// Field-level diff between two definition documents, used for the audit log. Values are
/// flattened to dotted paths and clipped; fields that can carry secrets are redacted.
/// </summary>
public static class DefinitionDiff
{
    private const int MaxValueLength = 240;

    private static readonly string[] VolatileFields = { "version", "updatedAt", "schemaVersion" };
    private static readonly string[] SensitiveFragments =
    {
        "password", "passwd", "secret", "token", "connectionstring", "apikey", "api_key",
        "privatekey", "credential", "authorization"
    };

    public static IReadOnlyList<AuditChange> Compare(JsonNode? before, JsonNode? after)
    {
        var left = Flatten(before as JsonObject);
        var right = Flatten(after as JsonObject);
        var changes = new List<AuditChange>();
        foreach (var key in left.Keys.Union(right.Keys, StringComparer.Ordinal))
        {
            if (VolatileFields.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
            left.TryGetValue(key, out var oldValue);
            right.TryGetValue(key, out var newValue);
            if (string.Equals(oldValue, newValue, StringComparison.Ordinal)) continue;
            if (IsSensitive(key))
            {
                // Never write secret values to the audit log, but still record that the field
                // changed (two redacted values differ from the real values internally).
                oldValue = oldValue is null ? null : "***";
                newValue = newValue is null ? null : "***";
            }
            changes.Add(new AuditChange(key, Clip(oldValue), Clip(newValue)));
        }
        return changes;
    }

    private static Dictionary<string, string?> Flatten(JsonObject? node)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (node is null) return result;
        Walk(node, "", result);
        return result;
    }

    private static void Walk(JsonNode? node, string prefix, Dictionary<string, string?> result)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var pair in obj)
                {
                    var path = prefix.Length == 0 ? pair.Key : prefix + "." + pair.Key;
                    Walk(pair.Value, path, result);
                }
                break;
            case JsonArray array:
                // Arrays (columns, cards, RLS rules) are compared as one value: item-level diffs
                // would be noisy and index paths mean little to an auditor.
                result[prefix] = array.ToJsonString();
                break;
            case null:
                result[prefix] = null;
                break;
            default:
                // ToString() returns the raw text (unquoted for strings, invariant for numbers /
                // dates / booleans); ToJsonString() would fail for non-string JsonValue<T> nodes.
                result[prefix] = node.ToString();
                break;
        }
    }

    private static bool IsSensitive(string path) =>
        SensitiveFragments.Any(fragment => path.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private static string? Clip(string? value)
    {
        if (value is null) return null;
        return value.Length <= MaxValueLength ? value : value[..MaxValueLength] + "…";
    }
}
