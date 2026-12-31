using System.Text.Json.Serialization;

namespace ReportStudio.Models;

/// <summary>
/// A free-form dashboard: one or more pixel-sized canvases holding absolutely positioned cards.
/// Cards bind to metrics / tables or hold static text and images.
/// </summary>
public sealed class DashboardDefinition : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;

    /// <summary>Folder inside the project; null / empty means 未分类.</summary>
    public string? Folder { get; set; }

    public string? Description { get; set; }

    /// <summary>Canvas size in CSS pixels. Unit only controls editor/ruler display (px | mm).</summary>
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 800;

    /// <summary>Display/editing unit for canvas rulers and geometry fields: px | mm.</summary>
    public string Unit { get; set; } = "px";

    public string Background { get; set; } = "#eef2f6";

    /// <summary>Designer-only draggable alignment guides, in canvas pixels.</summary>
    public List<DashboardGuide> Guides { get; set; } = new();

    /// <summary>theme | primary | custom; null keeps the legacy value-based inference.</summary>
    public string? BackgroundMode { get; set; }

    /// <summary>
    /// Report-level design tokens (palette, radius, shadow, font). Every token is optional;
    /// an empty/null token keeps the current appearance for that aspect. Applying the tokens
    /// to cards is a deterministic operation (<see cref="Dashboards.DashboardThemeApplier"/>),
    /// so the AI only ever proposes tokens, never per-card pixel styling.
    /// </summary>
    public DashboardTheme? Theme { get; set; }

    /// <summary>Parameters passed to every metric/table evaluation (e.g. period).</summary>
    public Dictionary<string, string> Params { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<DashboardCanvas> Canvases { get; set; } = new();
    public int Version { get; set; }
    public int SchemaVersion { get; set; } = DefinitionSchema.CurrentVersion;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    [JsonIgnore]
    public DashboardCanvas? StartCanvas =>
        Canvases?.FirstOrDefault(c => c.IsStart) ?? Canvases?.FirstOrDefault();
}

/// <summary>
/// Optional dashboard design tokens. Null/empty fields mean "not set": the app theme and each
/// card's own settings stay in charge. Colours are hex (#rgb / #rrggbb); radius is CSS pixels;
/// shadow is a tri-state switch; fontFamily "" keeps the app font.
/// </summary>
public sealed class DashboardTheme
{
    /// <summary>Main accent: chart series one and primary-emphasis surfaces.</summary>
    public string? Primary { get; set; }
    public string? Accent { get; set; }
    public string? Positive { get; set; }
    public string? Negative { get; set; }
    /// <summary>Canvas background when applied to the whole report.</summary>
    public string? Background { get; set; }
    /// <summary>Card surface (cards that are not transparent).</summary>
    public string? Surface { get; set; }
    public string? Text { get; set; }
    public string? Muted { get; set; }
    public string? Border { get; set; }
    public double? Radius { get; set; }
    /// <summary>Card inner padding in CSS pixels (0-64).</summary>
    public double? Padding { get; set; }
    public bool? Shadow { get; set; }
    /// <summary>"" keeps the app/card font; sans | serif | kai | mono.</summary>
    public string FontFamily { get; set; } = "";
    /// <summary>Optional explicit series palette; empty falls back to the default palette with Primary first.</summary>
    public List<string> ChartColors { get; set; } = new();
}

public sealed class DashboardGuide
{
    public string Id { get; set; } = "";
    /// <summary>vertical (x position) | horizontal (y position).</summary>
    public string Orientation { get; set; } = "vertical";
    public double Position { get; set; }
}

public sealed class DashboardCanvas
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public bool IsStart { get; set; }
    public List<DashboardCard> Cards { get; set; } = new();
}

/// <summary>One card on a canvas. <see cref="Type"/> is metric | chart | table | text | image.</summary>
public sealed class DashboardCard
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "metric";
    public string Title { get; set; } = "";
    /// <summary>Card title alignment: left | center | right.</summary>
    public string TitleAlign { get; set; } = "left";

    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 300;
    public double H { get; set; } = 180;
    public int Z { get; set; }

    // metric / chart / table bindings
    public string? MetricId { get; set; }
    /// <summary>Multiple series metrics for chart cards; MetricId stays the single/default binding.</summary>
    public List<string> MetricIds { get; set; } = new();
    public string? TableId { get; set; }
    /// <summary>Optional ReportTableLayout id/name; when set, the table card renders that layout instead of the flat table.</summary>
    public string? TableLayoutId { get; set; }
    public string? ChartType { get; set; } = "bar";
    public string? Format { get; set; }
    public int? MaxRows { get; set; } = 20;
    /// <summary>First data row shown by a table card (1-based), useful for splitting a table across canvases/pages.</summary>
    public int StartRow { get; set; } = 1;

    // metric card
    public string? Prefix { get; set; }
    public string? Suffix { get; set; }
    public double ValueSize { get; set; } = 42;

    // text card
    public string? Text { get; set; }
    public double FontSize { get; set; } = 15;
    public string Color { get; set; } = "#111827";
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public string Align { get; set; } = "left";

    /// <summary>Placeholders usable as {{key}} inside the text; each one resolves a scalar metric.</summary>
    public List<DashboardTextPlaceholder> Placeholders { get; set; } = new();

    // image card
    public string? ImageName { get; set; }
    public string Fit { get; set; } = "cover";

    // parameter input card (type = param)
    /// <summary>Key in <see cref="DashboardDefinition.Params"/> this card edits.</summary>
    public string? ParamName { get; set; }
    public string? ParamLabel { get; set; }
    /// <summary>text | select | date</summary>
    public string? ParamInput { get; set; } = "text";
    /// <summary>Options offered by a select input.</summary>
    public List<string> ParamOptions { get; set; } = new();
    /// <summary>Value used when Params has no entry for <see cref="ParamName"/>.</summary>
    public string? ParamDefault { get; set; }

    // chart card
    public bool ShowLegend { get; set; } = true;
    /// <summary>auto | top | right | bottom | left. Auto keeps the legacy behaviour.</summary>
    public string LegendPosition { get; set; } = "auto";
    /// <summary>Default distance in CSS px between the legend and the card border.</summary>
    public double LegendOffset { get; set; } = 6;
    /// <summary>Optional per-edge legend margins, e.g. "l20,t10" or "l20-t10"; unspecified edges use LegendOffset.</summary>
    public string? LegendOffsetSpec { get; set; }
    public bool ShowValues { get; set; }
    /// <summary>When true, line / area charts draw a smooth curve through the data points.</summary>
    public bool SmoothLine { get; set; }
    /// <summary>X-axis category labels to skip after each shown label; 0 (default) shows every label.</summary>
    public int XAxisSkip { get; set; }
    public string? ChartColor { get; set; }
    /// <summary>Per-series custom colours (aligned with evaluated series order); empty entries use the palette.</summary>
    public List<string> SeriesColors { get; set; } = new();

    // bar / line / pie cards can also read a category + value column from a table
    public string? CategoryColumn { get; set; }

    /// <summary>
    /// Column a cross-filter must target for this card to react. Scalar metric cards have no
    /// dimension of their own, so they only narrow when the picked field matches this column.
    /// </summary>
    public string? FilterColumn { get; set; }

    /// <summary>How many leading columns stay visible when the table card scrolls sideways.</summary>
    public int FreezeColumns { get; set; }

    /// <summary>Table card column names hidden by the “show columns” checkboxes.</summary>
    public List<string> HiddenColumns { get; set; } = new();
    /// <summary>Table cell / header alignment: left | center | right.</summary>
    public string CellAlign { get; set; } = "left";

    /// <summary>Second dimension column (heatmap rows / series).</summary>
    public string? SeriesColumn { get; set; }
    public string? ValueColumn { get; set; }
    /// <summary>Multiple value columns for table-driven multi-series charts; ValueColumn stays the single/default binding.</summary>
    public List<string> ValueColumns { get; set; } = new();

    // scatter / bubble cards read points from a table
    public string? XColumn { get; set; }
    public string? YColumn { get; set; }
    public string? SizeColumn { get; set; }
    public string? LabelColumn { get; set; }

    // frame
    public string Background { get; set; } = "#ffffff";
    /// <summary>theme | primary | custom; null keeps the legacy value-based inference.</summary>
    public string? BackgroundMode { get; set; }
    /// <summary>theme | primary | custom for text colour; null keeps the legacy inference.</summary>
    public string? TextColorMode { get; set; }
    /// <summary>Empty / null follows the theme font; sans | serif | kai | mono are fixed stacks.</summary>
    public string? FontFamily { get; set; } = "";
    public bool Transparent { get; set; }
    public string? BorderColor { get; set; } = "#e5e7eb";
    /// <summary>theme | primary | custom; null infers from legacy BorderColor.</summary>
    public string? BorderMode { get; set; }
    public double CornerRadius { get; set; } = 10;
    public double Padding { get; set; } = 16;
    public bool Shadow { get; set; } = true;

    /// <summary>Clicking this card in preview/export switches to another canvas.</summary>
    public string? LinkCanvasId { get; set; }
}

/// <summary>One {{key}} placeholder inside a text card, bound to a scalar metric.</summary>
public sealed class DashboardTextPlaceholder
{
    /// <summary>Token used in the text as {{Key}} (letters, digits, underscore).</summary>
    public string Key { get; set; } = "";
    public string? MetricId { get; set; }
    public string? Format { get; set; }
    public string? Prefix { get; set; }
    public string? Suffix { get; set; }
}
