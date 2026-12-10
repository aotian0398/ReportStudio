using System.Globalization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Wordprocessing;

namespace ReportStudio.Rendering;

/// <summary>
/// Conditional font colours for template tags: a value above / below a threshold, or its rank
/// inside a column (top 3 red, bottom 3 green).
/// </summary>
public sealed class ColorSpec
{
    private static readonly Regex ThresholdPattern = new(
        @"^(>=|<=|<>|!=|==|=|>|<)\s*(-?\d+(?:\.\d+)?)\s*=\s*(\S+)$", RegexOptions.Compiled);

    private static readonly Regex RankPattern = new(
        @"^(top|bottom)\s*(\d+)\s*=\s*(\S+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, string> NamedColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["red"] = "FF0000",
        ["green"] = "00B050",
        ["blue"] = "0070C0",
        ["orange"] = "ED7D31",
        ["yellow"] = "FFC000",
        ["purple"] = "7030A0",
        ["gray"] = "808080",
        ["grey"] = "808080",
        ["black"] = "000000",
        ["white"] = "FFFFFF",
        ["teal"] = "00B0A0",
        ["brown"] = "A0522D"
    };

    public List<ThresholdRule> Thresholds { get; } = new();
    public List<RankRule> Ranks { get; } = new();

    public bool IsEmpty => Thresholds.Count == 0 && Ranks.Count == 0;

    public sealed record ThresholdRule(string Operator, double Threshold, string Color);

    public sealed record RankRule(bool Top, int Count, string Color);

    /// <summary>
    /// Parses one clause body, e.g. <c>&gt;100=red,&lt;50=#00B050</c> or <c>top3=red,bottom3=green</c>.
    /// Unknown pieces are ignored so a typo degrades to "no colour" instead of failing the report.
    /// </summary>
    public void Add(string body, bool rank)
    {
        foreach (var piece in (body ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rank)
            {
                var match = RankPattern.Match(piece);
                if (!match.Success) continue;
                if (!int.TryParse(match.Groups[2].Value, out var count) || count <= 0) continue;
                if (NormalizeColor(match.Groups[3].Value) is not { } color) continue;
                Ranks.Add(new RankRule(
                    string.Equals(match.Groups[1].Value, "top", StringComparison.OrdinalIgnoreCase), count, color));
                continue;
            }

            var threshold = ThresholdPattern.Match(piece);
            if (!threshold.Success) continue;
            if (!double.TryParse(threshold.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture,
                    out var value)) continue;
            if (NormalizeColor(threshold.Groups[3].Value) is not { } hex) continue;
            Thresholds.Add(new ThresholdRule(threshold.Groups[1].Value, value, hex));
        }
    }

    /// <summary>The colour for a single value (thresholds only, or a rank over a one-item series).</summary>
    public string? Resolve(double value) => Resolve(value, null);

    /// <summary>
    /// Rank rules win over threshold rules. <paramref name="series"/> is the whole column (null for an
    /// inline value, in which case rank rules are skipped). Ties share a rank.
    /// </summary>
    public string? Resolve(double value, IReadOnlyList<double>? series)
    {
        if (Ranks.Count > 0 && series is { Count: > 0 })
        {
            var fromTop = 1 + series.Count(item => item > value);
            var fromBottom = 1 + series.Count(item => item < value);
            foreach (var rule in Ranks)
            {
                if (rule.Top ? fromTop <= rule.Count : fromBottom <= rule.Count) return rule.Color;
            }
        }

        foreach (var rule in Thresholds)
        {
            var hit = rule.Operator switch
            {
                ">" => value > rule.Threshold,
                ">=" => value >= rule.Threshold,
                "<" => value < rule.Threshold,
                "<=" => value <= rule.Threshold,
                "=" or "==" => Math.Abs(value - rule.Threshold) < 1e-9,
                "!=" or "<>" => Math.Abs(value - rule.Threshold) >= 1e-9,
                _ => false
            };
            if (hit) return rule.Color;
        }

        return null;
    }

    /// <summary>Accepts <c>red</c> / <c>#FF0000</c> / <c>FF0000</c>.</summary>
    public static string? NormalizeColor(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0) return null;
        if (NamedColors.TryGetValue(value, out var named)) return named;

        var hex = value.TrimStart('#');
        if (hex.Length == 6 && hex.All(Uri.IsHexDigit)) return hex.ToUpperInvariant();
        if (hex.Length == 3 && hex.All(Uri.IsHexDigit))
            return string.Concat(hex.Select(ch => new string(ch, 2))).ToUpperInvariant();
        return null;
    }

    /// <summary>Applies (or replaces) the run colour, keeping the OOXML element order valid.</summary>
    public static void ApplyColor(Run run, string color)
    {
        var props = run.RunProperties ?? (run.RunProperties = new RunProperties());
        foreach (var old in props.Elements<Color>().ToList()) old.Remove();

        var element = new Color { Val = color };
        var order = PropertyOrder.IndexOf("color");
        foreach (var child in props.ChildElements)
        {
            var name = child.LocalName;
            var index = PropertyOrder.IndexOf(name);
            if (index > order)
            {
                props.InsertBefore(element, child);
                return;
            }
        }
        props.Append(element);
    }

    // RunProperties schema order (only the entries we may meet need to be right).
    private static readonly List<string> PropertyOrder = new()
    {
        "rStyle", "rFonts", "b", "bCs", "i", "iCs", "caps", "smallCaps", "strike", "dstrike",
        "outline", "shadow", "emboss", "imprint", "noProof", "snapToGrid", "vanish", "webHidden",
        "color", "spacing", "w", "kern", "position", "sz", "szCs", "highlight", "u", "effect",
        "bdr", "shd", "fitText", "vertAlign", "rtl", "cs", "em", "lang", "eastAsianLayout",
        "specVanish", "oMath"
    };
}
