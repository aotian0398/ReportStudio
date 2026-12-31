using ReportStudio.Models;

namespace ReportStudio.Dashboards;

public sealed class DashboardLayoutOptions
{
    /// <summary>Grid columns; 12 is the default and the value the designer previews with.</summary>
    public int Columns { get; set; } = 12;
    public double Margin { get; set; } = 24;
    public double Gutter { get; set; } = 16;
    public double MinCardHeight { get; set; } = 60;
}

/// <summary>
/// Optional explicit arrangement proposed by the user or the AI: rows of cards in reading order.
/// Spans are relative column weights (1-12), not pixels; the engine turns them into geometry.
/// Cards not listed in the plan are appended after the planned rows in automatic rows, so a plan
/// can never drop a card.
/// </summary>
public sealed class DashboardLayoutPlan
{
    public List<DashboardLayoutRow> Rows { get; set; } = new();
}

public sealed class DashboardLayoutRow
{
    public List<DashboardLayoutItem> Cards { get; set; } = new();
    /// <summary>Optional row height in canvas pixels; when absent the tallest card in the row wins.</summary>
    public double? Height { get; set; }
}

public sealed class DashboardLayoutItem
{
    public string CardId { get; set; } = "";
    /// <summary>Relative width in grid columns (1-24); 0/absent derives the span from the card type and current width.</summary>
    public int? Span { get; set; }
}

public readonly record struct DashboardRect(double X, double Y, double W, double H);

/// <summary>
/// Deterministic grid layout for one canvas. Without a plan, cards are read in their current
/// reading order (top-to-bottom, left-to-right) and packed into rows on a grid. With a plan, the
/// rows, card order and column spans come from the plan. Either way every row stretches flush to
/// the usable width, cards in a row share one height, rows shrink gaps / scale heights to fit,
/// and the result never overlaps or leaves the canvas. A model only ever picks order and spans —
/// it never emits pixel coordinates, which is what makes AI layout proposals reliable and testable.
/// </summary>
public static class DashboardLayoutEngine
{
    private sealed record RowSpec(List<(DashboardCard Card, int Span)> Items, double? Height, bool Explicit);

    public static Dictionary<string, DashboardRect> Arrange(IReadOnlyList<DashboardCard>? cards,
        double canvasWidth, double canvasHeight, DashboardLayoutOptions? options = null,
        DashboardLayoutPlan? plan = null)
    {
        var result = new Dictionary<string, DashboardRect>(StringComparer.OrdinalIgnoreCase);
        var list = (cards ?? Array.Empty<DashboardCard>())
            .Where(card => card is not null && !string.IsNullOrWhiteSpace(card.Id))
            .ToList();
        if (list.Count == 0 || !double.IsFinite(canvasWidth) || !double.IsFinite(canvasHeight) ||
            canvasWidth <= 0 || canvasHeight <= 0)
            return result;

        var opt = options ?? new DashboardLayoutOptions();
        var columns = Math.Clamp(opt.Columns, 1, 24);
        var margin = Clamp(double.IsFinite(opt.Margin) ? opt.Margin : 24, 0, Math.Min(canvasWidth, canvasHeight) / 3);
        var gutter = Clamp(double.IsFinite(opt.Gutter) ? opt.Gutter : 16, 0, canvasWidth / 10);
        var usableW = canvasWidth - margin * 2;
        var usableH = canvasHeight - margin * 2;

        if (usableW < 40 || usableH < 40)
        {
            // Tiny canvas: drop the frame instead of producing negative areas.
            margin = 0;
            gutter = 0;
            usableW = canvasWidth;
            usableH = canvasHeight;
        }

        // Too many gutters for the width would leave zero-width columns: drop them.
        if (columns > 1 && (usableW - gutter * (columns - 1)) / columns < 12) gutter = 0;

        // Reading order: cards already roughly on one line count as one row, then left to right.
        var ordered = list.Select((card, index) => (card, index))
            .OrderBy(item => Math.Round(Finite(item.card.Y, 0) / 8))
            .ThenBy(item => Finite(item.card.X, 0))
            .ThenBy(item => item.card.Z)
            .ThenBy(item => item.index)
            .Select(item => item.card)
            .ToList();

        var byId = new Dictionary<string, DashboardCard>(StringComparer.OrdinalIgnoreCase);
        foreach (var card in ordered) byId.TryAdd(card.Id, card);

        var rows = new List<RowSpec>();
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var planRow in plan?.Rows ?? new List<DashboardLayoutRow>())
        {
            if (planRow?.Cards is null) continue;
            var items = new List<(DashboardCard Card, int Span)>();
            foreach (var item in planRow.Cards)
            {
                var id = (item?.CardId ?? "").Trim();
                if (id.Length == 0 || !byId.TryGetValue(id, out var card) || !planned.Add(card.Id)) continue;
                var span = item!.Span is { } requested && requested > 0
                    ? Math.Clamp(requested, 1, 24)
                    : DesiredSpan(card, columns, usableW);
                items.Add((card, span));
            }
            if (items.Count > 0) rows.Add(new RowSpec(items, planRow.Height, true));
        }

        // Unplanned cards (all cards when no plan matched anything) keep their reading order in
        // automatic rows after the planned rows.
        var rest = ordered.Where(card => !planned.Contains(card.Id)).ToList();
        if (rest.Count > 0)
        {
            var current = new List<(DashboardCard Card, int Span)>();
            var used = 0;
            foreach (var card in rest)
            {
                var span = DesiredSpan(card, columns, usableW);
                if (current.Count > 0 && (span >= columns || used + span > columns))
                {
                    rows.Add(new RowSpec(current, null, false));
                    current = new List<(DashboardCard Card, int Span)>();
                    used = 0;
                }
                current.Add((card, span));
                used += span;
            }
            if (current.Count > 0) rows.Add(new RowSpec(current, null, false));
        }

        var minHeight = Clamp(double.IsFinite(opt.MinCardHeight) ? opt.MinCardHeight : 60, 10, usableH);
        var heights = rows
            .Select(row =>
            {
                if (row.Explicit && row.Height is { } explicitHeight &&
                    double.IsFinite(explicitHeight) && explicitHeight > 0)
                    return Clamp(explicitHeight, Math.Min(20, usableH), usableH);
                return Math.Max(minHeight, row.Items.Max(item => Finite(item.Card.H, 180)));
            })
            .ToList();

        // Fit the stack into the canvas: shrink the row gaps first, then scale the row heights.
        // Positions are never rounded after the fit, so the last row cannot drift past the canvas.
        var rowGap = gutter;
        if (heights.Sum() + rowGap * Math.Max(0, rows.Count - 1) > usableH)
        {
            var sum = heights.Sum();
            if (sum <= usableH)
            {
                rowGap = rows.Count > 1 ? Math.Max(0, (usableH - sum) / (rows.Count - 1)) : 0;
            }
            else
            {
                rowGap = 0;
                var scale = usableH / sum;
                heights = heights.Select(h => h * scale).ToList();
            }
        }

        var y = margin;
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var height = heights[r];
            var count = row.Items.Count;
            var shareArea = usableW - gutter * (count - 1);
            var rowSpans = row.Items.Sum(item => item.Span);
            var x = margin;

            for (var i = 0; i < count; i++)
            {
                var item = row.Items[i];
                var available = Math.Max(1, margin + usableW - x);
                double width;
                if (i == count - 1)
                {
                    // The last card closes the row exactly on the right margin.
                    width = available;
                }
                else
                {
                    width = Math.Floor(shareArea * item.Span / rowSpans);
                    width = Math.Max(1, Math.Min(width, available));
                }

                result[item.Card.Id] = new DashboardRect(x, y, width, Math.Max(1, height));
                x += width + gutter;
            }

            y += height + rowGap;
        }

        return result;
    }

    /// <summary>
    /// How many grid columns a card wants. Based on its type (KPI tiles, charts, tables, text,
    /// images, parameter inputs) and on how wide it currently is, so a deliberate wide chart
    /// keeps its weight after arranging.
    /// </summary>
    private static int DesiredSpan(DashboardCard card, int columns, double usableW)
    {
        var type = (card.Type ?? "").Trim().ToLowerInvariant();
        var ratio = usableW > 0 ? Clamp(Finite(card.W, 300) / usableW, 0.05, 1.0) : 1.0;
        var fromWidth = Math.Clamp((int)Math.Round(ratio * columns), 1, columns);

        switch (type)
        {
            case "table":
                return columns;
            case "metric":
            case "param":
                return Math.Clamp(fromWidth <= 1 ? 2 : fromWidth, Math.Min(2, columns), Math.Min(4, columns));
            case "chart":
                return Math.Clamp(fromWidth, Math.Min(4, columns), columns);
            case "text":
                return Finite(card.W, 300) >= usableW * 0.5
                    ? columns
                    : Math.Clamp(fromWidth, Math.Min(3, columns), columns);
            case "image":
                return Math.Clamp(fromWidth, Math.Min(3, columns), columns);
            default:
                return Math.Clamp(fromWidth, Math.Min(2, columns), Math.Min(6, columns));
        }
    }

    private static double Finite(double value, double fallback) => double.IsFinite(value) ? value : fallback;

    private static double Clamp(double value, double min, double max) => Math.Max(min, Math.Min(max, value));
}
