using System.Globalization;
using System.Text.RegularExpressions;

namespace ReportStudio.Dashboards;

/// <summary>Resolved legend margins in CSS pixels for each edge.</summary>
public readonly record struct LegendOffsets(double Top, double Right, double Bottom, double Left);

/// <summary>
/// Parses compact legend border offsets such as <c>l20,t10,r20,b15</c> or <c>l20-t10</c>.
/// Letters stand for Left / Top / Right / Bottom; separators may be commas, hyphens,
/// semicolons or whitespace. Unspecified edges keep the legacy uniform offset.
/// </summary>
public static class LegendOffsetParser
{
    public const double MaxOffset = 2000;
    public const double DefaultOffset = 6;

    private static readonly Regex Token = new(
        @"(?<side>[ltrbLTRB])\s*(?<value>\d+(?:\.\d+)?)",
        RegexOptions.Compiled);

    public static LegendOffsets Resolve(string? spec, double fallback)
    {
        var baseOffset = double.IsFinite(fallback) ? Math.Clamp(fallback, 0, MaxOffset) : DefaultOffset;
        var top = baseOffset;
        var right = baseOffset;
        var bottom = baseOffset;
        var left = baseOffset;
        foreach (Match match in Token.Matches(spec ?? ""))
        {
            if (!double.TryParse(match.Groups["value"].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var value))
                continue;
            value = Math.Clamp(value, 0, MaxOffset);
            switch (char.ToLowerInvariant(match.Groups["side"].Value[0]))
            {
                case 't': top = value; break;
                case 'r': right = value; break;
                case 'b': bottom = value; break;
                case 'l': left = value; break;
            }
        }
        return new LegendOffsets(Round(top), Round(right), Round(bottom), Round(left));
    }

    /// <summary>Canonicalizes a shorthand string to l/t/r/b order, or null when no token parses.</summary>
    public static string? Normalize(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        double? top = null, right = null, bottom = null, left = null;
        foreach (Match match in Token.Matches(spec))
        {
            if (!double.TryParse(match.Groups["value"].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var value))
                continue;
            value = Round(Math.Clamp(value, 0, MaxOffset));
            switch (char.ToLowerInvariant(match.Groups["side"].Value[0]))
            {
                case 't': top = value; break;
                case 'r': right = value; break;
                case 'b': bottom = value; break;
                case 'l': left = value; break;
            }
        }
        var parts = new List<string>();
        if (left is not null) parts.Add("l" + Format(left.Value));
        if (top is not null) parts.Add("t" + Format(top.Value));
        if (right is not null) parts.Add("r" + Format(right.Value));
        if (bottom is not null) parts.Add("b" + Format(bottom.Value));
        return parts.Count == 0 ? null : string.Join(",", parts);
    }

    private static double Round(double value) => Math.Round(value, 2);

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
