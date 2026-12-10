namespace ReportStudio.Rendering;

/// <summary>
/// Splits a tag's format spec into a number format and optional colour clauses.
/// <code>
/// {{t:tbl.amount|0.00}}                              number format only
/// {{t:tbl.amount|color:&gt;100=red,&lt;50=green|0.00}}    thresholds + format
/// {{t:tbl.amount|rank:top3=red,bottom3=green}}       rank inside the column
/// </code>
/// </summary>
public static class TagFormat
{
    public static (string? Format, ColorSpec? Colors) Split(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return (null, null);

        var remaining = new List<string>();
        ColorSpec? colors = null;

        foreach (var part in spec.Split('|', StringSplitOptions.TrimEntries))
        {
            if (part.Length == 0) continue;

            if (part.StartsWith("color:", StringComparison.OrdinalIgnoreCase))
            {
                colors ??= new ColorSpec();
                colors.Add(part[6..], rank: false);
                continue;
            }

            if (part.StartsWith("rank:", StringComparison.OrdinalIgnoreCase))
            {
                colors ??= new ColorSpec();
                colors.Add(part[5..], rank: true);
                continue;
            }

            remaining.Add(part);
        }

        // Everything that is not a colour clause stays in the format spec, so the existing
        // conditional-metric syntax ("&gt;0:增加|&lt;0:减少|0.00") keeps working untouched.
        var format = remaining.Count == 0 ? null : string.Join("|", remaining);
        return (format, colors is { IsEmpty: false } ? colors : null);
    }
}
