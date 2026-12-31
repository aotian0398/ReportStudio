using ReportStudio.Models;

namespace ReportStudio.Dashboards;

/// <summary>
/// Structured design interpretation of a reference image returned by the vision model: the
/// report style tokens and the rows / blocks of the layout. It never carries pixel coordinates —
/// the layout engine computes geometry from rows and relative spans. Regions whose data binding
/// cannot be resolved are degraded to text cards instead of inventing data.
/// </summary>
public sealed class DashboardDesignSpec
{
    public string? Title { get; set; }
    public string? Summary { get; set; }
    /// <summary>Optional nearest curated preset key (default / business / cockpit / warm).</summary>
    public string? Preset { get; set; }
    public DashboardTheme? Style { get; set; }
    public List<DashboardDesignRow> Rows { get; set; } = new();
}

public sealed class DashboardDesignRow
{
    public double? Height { get; set; }
    public List<DashboardDesignBlock> Cards { get; set; } = new();
}

public sealed class DashboardDesignBlock
{
    /// <summary>metric | chart | table | text; aliases such as kpi or line_chart are normalised.</summary>
    public string? Role { get; set; }
    public string? Title { get; set; }
    public string? MetricId { get; set; }
    public string? TableId { get; set; }
    public string? ChartType { get; set; }
    /// <summary>Relative column weight 1-24; omitted lets the layout engine derive it.</summary>
    public int? Span { get; set; }
    /// <summary>Optional annotation / placeholder text for text blocks or degraded regions.</summary>
    public string? Text { get; set; }
}
