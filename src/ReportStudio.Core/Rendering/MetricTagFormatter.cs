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

    public sealed record Spec(string? Format, List<Condition> Conditions, string? ElseLabel);

    public static Spec Parse(string? spec)
    {
        string? format = null;
        string? elseLabel = null;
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

            format = part;
        }

        return new Spec(format, conditions, elseLabel);
    }

    public static string Render(double? value, string? spec, string? defaultFormat = null)
    {
        if (value is null) return "";

        var parsed = Parse(spec);
        var format = parsed.Format ?? defaultFormat;
        var number = value.Value;

        foreach (var condition in parsed.Conditions)
        {
            if (!Matches(condition.Operator, number, condition.Threshold)) continue;
            return condition.Label + ValueFormatter.Format(Math.Abs(number), format);
        }

        if (parsed.ElseLabel is not null)
            return parsed.ElseLabel + ValueFormatter.Format(number, format);

        return ValueFormatter.Format(number, format);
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
