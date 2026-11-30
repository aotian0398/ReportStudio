using System.Globalization;
using System.Text.RegularExpressions;
using ReportStudio.Metrics;

namespace ReportStudio.Rendering;

/// <summary>
/// Renders a metric value for a template tag, including optional sign conditions:
/// <c>{{m:delta|&gt;0:增加|&lt;0:减少|0.00}}</c>. The first matching condition supplies a prefix
/// and the number is rendered as an absolute value (the prefix carries the direction).
/// </summary>
public static class MetricTagFormatter
{
    private static readonly Regex ConditionPattern = new(
        @"^\s*(>=|<=|<>|!=|==|=|>|<)\s*(-?\d+(?:\.\d+)?)\s*:\s*(.*)$", RegexOptions.Compiled);

    private static readonly Regex ElsePattern = new(@"^\s*else\s*:\s*(.*)$", RegexOptions.Compiled);

    public sealed record Condition(string Operator, double Threshold, string Label);

    public sealed record Spec(string? Format, List<Condition> Conditions, string? ElseLabel,
        string Prefix = "", string Suffix = "");

    public static Spec Parse(string? spec)
    {
        string? format = null;
        string? elseLabel = null;
        var prefix = "";
        var suffix = "";
        var conditions = new List<Condition>();

        foreach (var part in (spec ?? "").Split('|', StringSplitOptions.TrimEntries))
        {
            if (part.Length == 0) continue;

            var condition = ConditionPattern.Match(part);
            if (condition.Success &&
                double.TryParse(condition.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture,
                    out var threshold))
            {
                conditions.Add(new Condition(condition.Groups[1].Value, threshold, condition.Groups[3].Value.Trim()));
                continue;
            }

            var elseMatch = ElsePattern.Match(part);
            if (elseMatch.Success)
            {
                elseLabel = elseMatch.Groups[1].Value.Trim();
                continue;
            }

            if (part.StartsWith("pre:", StringComparison.OrdinalIgnoreCase))
            {
                prefix = part[4..];
                continue;
            }

            if (part.StartsWith("post:", StringComparison.OrdinalIgnoreCase))
            {
                suffix = part[5..];
                continue;
            }

            format = part;
        }

        return new Spec(format, conditions, elseLabel, prefix, suffix);
    }

    /// <summary>
    /// Renders the value. A condition/else label without <c>{}</c> is a prefix ("增加12"); a label
    /// may place the number anywhere with <c>{}</c> ("{}↑" → "12↑", "增加{}个" → "增加12个").
    /// Unconditional <c>pre:</c> / <c>post:</c> clauses wrap the result ("12个").
    /// </summary>
    public static string Render(double? value, string? spec, string? defaultFormat = null)
    {
        if (value is null) return "";

        var parsed = Parse(spec);
        var format = parsed.Format ?? defaultFormat;
        var number = value.Value;

        string label = "";
        var matched = false;
        foreach (var condition in parsed.Conditions)
        {
            if (!Matches(condition.Operator, number, condition.Threshold)) continue;
            label = condition.Label;
            matched = true;
            break;
        }

        var rendered = ValueFormatter.Format(matched ? Math.Abs(number) : number, format);
        if (matched && label.Contains("{}"))
            rendered = label.Replace("{}", rendered);
        else if (matched)
            rendered = label + rendered;
        else if (parsed.ElseLabel is not null)
            rendered = parsed.ElseLabel.Contains("{}")
                ? parsed.ElseLabel.Replace("{}", rendered)
                : parsed.ElseLabel + rendered;

        return parsed.Prefix + rendered + parsed.Suffix;
    }

    private static bool Matches(string op, double value, double threshold) => op switch
    {
        ">" => value > threshold,
        ">=" => value >= threshold,
        "<" => value < threshold,
        "<=" => value <= threshold,
        "=" or "==" => Math.Abs(value - threshold) < 1e-9,
        "!=" or "<>" => Math.Abs(value - threshold) >= 1e-9,
        _ => false
    };
}
