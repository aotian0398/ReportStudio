using System.Text.Json;

namespace ReportStudio.BiAgent;

public sealed class ReportPlanItem
{
    public string Title { get; set; } = "";
    public string? Detail { get; set; }
}

/// <summary>
/// The structured report plan submitted through <c>submit_report_plan</c>. In "confirm-plan"
/// mode the run pauses here until the user approves the plan or sends revision feedback.
/// </summary>
public sealed class ReportPlan
{
    public string Title { get; set; } = "";
    public string? Period { get; set; }
    public string? Scope { get; set; }
    public List<string> DataSources { get; set; } = new();
    public List<ReportPlanItem> Metrics { get; set; } = new();
    public List<ReportPlanItem> Sections { get; set; } = new();
    public List<string> Assumptions { get; set; } = new();
    public List<string> OpenQuestions { get; set; } = new();
    public List<string> Outputs { get; set; } = new();
    public string? RawJson { get; set; }

    public static ReportPlan Parse(JsonElement args)
    {
        var plan = new ReportPlan { RawJson = args.ValueKind == JsonValueKind.Object ? args.GetRawText() : "{}" };
        if (args.ValueKind != JsonValueKind.Object) return plan;
        plan.Title = ReadText(args, "title") ?? ReadText(args, "name") ?? "";
        plan.Period = ReadText(args, "period") ?? ReadText(args, "reportPeriod");
        plan.Scope = ReadText(args, "scope") ?? ReadText(args, "objective");
        plan.DataSources = ReadList(args, "dataSources", "data_sources", "sources");
        plan.Metrics = ReadItems(args, "metrics", "kpis", "indicators");
        plan.Sections = ReadItems(args, "sections", "outline", "chapters");
        plan.Assumptions = ReadList(args, "assumptions");
        plan.OpenQuestions = ReadList(args, "openQuestions", "open_questions", "questions");
        plan.Outputs = ReadList(args, "outputs", "formats");
        return plan;
    }

    private static bool TryGet(JsonElement args, out JsonElement value, params string[] names)
    {
        foreach (var property in args.EnumerateObject())
        {
            if (names.Any(name => string.Equals(name, property.Name, StringComparison.OrdinalIgnoreCase)))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? ReadText(JsonElement args, params string[] names)
    {
        if (!TryGet(args, out var value, names)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => NullIfEmpty(value.GetString()),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            JsonValueKind.Object or JsonValueKind.Array => value.GetRawText(),
            _ => null
        };
    }

    private static List<string> ReadList(JsonElement args, params string[] names)
    {
        var result = new List<string>();
        if (!TryGet(args, out var value, names)) return result;
        if (value.ValueKind == JsonValueKind.String)
        {
            var text = NullIfEmpty(value.GetString());
            if (text is not null) result.Add(text);
            return result;
        }
        if (value.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in value.EnumerateArray())
        {
            var text = item.ValueKind switch
            {
                JsonValueKind.String => item.GetString(),
                JsonValueKind.Object => ReadText(item, "name", "title", "table", "detail", "purpose", "description") ??
                                        item.GetRawText(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => item.GetRawText()
            };
            text = NullIfEmpty(text);
            if (text is not null) result.Add(text);
        }
        return result;
    }

    private static List<ReportPlanItem> ReadItems(JsonElement args, params string[] names)
    {
        var result = new List<ReportPlanItem>();
        if (!TryGet(args, out var value, names)) return result;
        if (value.ValueKind == JsonValueKind.String)
        {
            foreach (var line in (value.GetString() ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                result.Add(new ReportPlanItem { Title = line });
            return result;
        }
        if (value.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var text = NullIfEmpty(item.GetString());
                if (text is not null) result.Add(new ReportPlanItem { Title = text });
            }
            else if (item.ValueKind == JsonValueKind.Object)
            {
                var title = ReadText(item, "name", "title", "metric", "section", "heading") ?? "项目";
                var detail = ReadText(item, "definition", "formula", "content", "description", "purpose", "visuals", "chart");
                result.Add(new ReportPlanItem { Title = title, Detail = detail });
            }
        }
        return result;
    }

    private static string? NullIfEmpty(string? text)
    {
        var trimmed = (text ?? "").Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
