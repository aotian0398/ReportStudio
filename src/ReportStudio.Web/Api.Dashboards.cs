using System.Text;
using System.Text.RegularExpressions;
using ReportStudio.Data;
using ReportStudio.Parameters;
using ReportStudio.Dashboards;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Tables;

namespace ReportStudio;

public sealed class DashboardDataRequest
{
    public DashboardDefinition Dashboard { get; set; } = new();
    public string? CanvasId { get; set; }

    /// <summary>Evaluate only these cards (designer edits one card at a time).</summary>
    public List<string>? CardIds { get; set; }

    /// <summary>Bypass the short-lived card result cache (explicit refresh).</summary>
    public bool Refresh { get; set; }

    /// <summary>Cross-filter picked on another card: source card, column and value(s).</summary>
    public string? CrossCardId { get; set; }
    public string? CrossField { get; set; }
    public string? CrossValue { get; set; }

    /// <summary>Multiple picks (Ctrl+click); takes precedence over <see cref="CrossValue"/>.</summary>
    public List<string>? CrossValues { get; set; }
}

public sealed class DashboardLayoutRequest
{
    public DashboardDefinition Dashboard { get; set; } = new();
    public string? CanvasId { get; set; }
    /// <summary>Optional rows/spans plan; absent means the automatic type-based arrangement.</summary>
    public DashboardLayoutPlan? Plan { get; set; }
}

public sealed class DashboardThemeApplyRequest
{
    public DashboardDefinition Dashboard { get; set; } = new();
    /// <summary>When set (and CardIds is empty), only cards on this canvas are restyled.</summary>
    public string? CanvasId { get; set; }
    /// <summary>Explicit card ids to restyle; empty restyles the whole report or one canvas.</summary>
    public List<string>? CardIds { get; set; }
}

public static class DashboardApi
{
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    private static readonly Regex FileNamePattern = new("^[A-Za-z0-9_.-]{1,100}$", RegexOptions.Compiled);
    private static readonly string[] CardTypes = { "metric", "chart", "table", "text", "image", "param" };
    private static readonly Regex PlaceholderKey = new("^[A-Za-z0-9_.-]{1,40}$", RegexOptions.Compiled);

    public static void MapDashboardApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");
        api.WithDefinitionConflicts();

        // ------------------------------------------------------------ CRUD

        api.MapGet("/dashboards", (ReportStore store, TenantAuthorization auth) => Results.Ok(auth.Filter(store.Dashboards)
            .OrderByDescending(d => d.UpdatedAt)
            .Select(d => new
            {
                d.Id,
                d.Name,
                d.Project,
                d.Description,
                d.Width,
                d.Height,
                d.Background,
                d.BackgroundMode,
                d.UpdatedAt,
                canvasCount = d.Canvases?.Count ?? 0,
                canvases = (d.Canvases ?? new List<DashboardCanvas>()).Select(c => new { c.Id, c.Name, c.IsStart }),
                cardCount = (d.Canvases ?? new List<DashboardCanvas>()).Sum(c => c.Cards?.Count ?? 0)
            })));

        api.MapGet("/dashboards/{id}", (string id, ReportStore store, TenantAuthorization auth) =>
        {
            var dashboard = Find(store, id);
            if (dashboard is null) return Results.NotFound(new { error = "报告不存在" });
            if (auth.GuardDefinition(dashboard) is { } denied) return denied;
            return Results.Ok(dashboard);
        });

        api.MapPost("/dashboards", (DashboardDefinition input, ReportStore store, TenantAuthorization auth) =>
        {
            var error = ValidateAndNormalize(input);
            if (error is not null) return Results.BadRequest(new { error });

            if (auth.GuardWrite(store.FindDefinition(DefinitionKind.Dashboard, input.Id), input.Project, input.Folder)
                is { } denied) return denied;
            if (GuardReferences(input, store, auth) is { } referenceDenied) return referenceDenied;

            store.Save(input);
            return Results.Ok(input);
        });

        api.MapDelete("/dashboards/{id}", (string id, ReportStore store, IBlobStore blobs,
            TenantAuthorization auth) =>
        {
            var dashboard = Find(store, id);
            if (dashboard is null) return Results.NotFound();
            if (auth.GuardDefinition(dashboard) is { } denied) return denied;

            var images = (dashboard.Canvases ?? new List<DashboardCanvas>())
                .SelectMany(c => c.Cards ?? new List<DashboardCard>())
                .Where(c => string.Equals(c.Type, "image", StringComparison.OrdinalIgnoreCase))
                .Select(c => (c.ImageName ?? "").Trim())
                .Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var count = store.DeleteDashboard(id) ? 1 : 0;
            if (count == 0) return Results.NotFound();

            // Delete images no longer referenced by any dashboard (best effort).
            var used = new HashSet<string>(
                store.Dashboards
                    .SelectMany(d => d.Canvases ?? new List<DashboardCanvas>())
                    .SelectMany(c => c.Cards ?? new List<DashboardCard>())
                    .Where(c => string.Equals(c.Type, "image", StringComparison.OrdinalIgnoreCase))
                    .Select(c => (c.ImageName ?? "").Trim())
                    .Where(n => n.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            foreach (var name in images.Where(n => !used.Contains(n)))
            {
                if (!FileNamePattern.IsMatch(name) || name.Contains("..")) continue;
                blobs.Delete(BlobArea.Image, name);
            }

            return Results.Ok(new { removed = count });
        });

        // ------------------------------------------------------------ data

        api.MapGet("/dashboards/{id}/data", (string id, string? canvasId, string? cards, bool? refresh,
            string? xfCard, string? xfField, string? xfValue, string? xfValues,
            TenantContext context, MetricEngine metrics, TableEngine tables,
            ParameterOptionsResolver parameterOptions, TenantAuthorization auth) =>
        {
            var dashboard = Find(context.Store, id);
            if (dashboard is null) return Results.NotFound(new { error = "报告不存在" });
            if (auth.GuardDefinition(dashboard) is { } denied) return denied;
            return Evaluate(dashboard, canvasId, context.Store, metrics, tables, parameterOptions, ParseCards(cards),
                refresh == true, context.Tenant?.Id, ParseCrossFilter(xfCard, xfField, xfValue, SplitValues(xfValues)));
        });

        // Evaluates an unsaved dashboard (designer refresh without saving first).
        api.MapPost("/dashboards/data", (DashboardDataRequest request, TenantContext context,
            MetricEngine metrics, TableEngine tables, ParameterOptionsResolver parameterOptions,
            TenantAuthorization auth) =>
        {
            var dashboard = request.Dashboard ?? new DashboardDefinition();
            if (auth.GuardWrite(context.Store.FindDefinition(DefinitionKind.Dashboard, dashboard.Id),
                    ProjectDefaults.Normalize(dashboard.Project), dashboard.Folder) is { } denied) return denied;
            if (GuardReferences(dashboard, context.Store, auth) is { } referenceDenied) return referenceDenied;
            return Evaluate(dashboard, request.CanvasId, context.Store, metrics, tables, parameterOptions,
                request.CardIds, request.Refresh, context.Tenant?.Id,
                ParseCrossFilter(request.CrossCardId, request.CrossField, request.CrossValue, request.CrossValues));
        });

        // ------------------------------------------------------------ layout / theme

        // Deterministic grid arrangement of one canvas. The dashboard is not saved here; the
        // designer applies the returned rectangles (and can undo them).
        api.MapPost("/dashboards/auto-layout", (DashboardLayoutRequest request) =>
        {
            var dashboard = request.Dashboard;
            if (dashboard is null) return Results.BadRequest(new { error = "缺少报告定义" });

            var canvases = dashboard.Canvases ?? new List<DashboardCanvas>();
            var canvas = (!string.IsNullOrWhiteSpace(request.CanvasId)
                    ? canvases.FirstOrDefault(c => string.Equals(c.Id, request.CanvasId, StringComparison.OrdinalIgnoreCase))
                    : null)
                ?? dashboard.StartCanvas
                ?? canvases.FirstOrDefault();
            if (canvas is null)
                return Results.Ok(new { canvasId = "", placements = Array.Empty<object>() });

            var placements = DashboardLayoutEngine.Arrange(canvas.Cards, dashboard.Width, dashboard.Height, null, request.Plan);
            return Results.Ok(new
            {
                canvasId = canvas.Id,
                placements = placements.Select(pair => new
                {
                    cardId = pair.Key,
                    x = pair.Value.X,
                    y = pair.Value.Y,
                    w = pair.Value.W,
                    h = pair.Value.H
                })
            });
        });

        // Applies the report's theme tokens to cards (whole report, one canvas or explicit cards)
        // and returns the updated, unsaved dashboard. Styling stays a deterministic operation.
        api.MapPost("/dashboards/apply-theme", (DashboardThemeApplyRequest request) =>
        {
            var dashboard = request.Dashboard;
            if (dashboard is null) return Results.BadRequest(new { error = "缺少报告定义" });

            dashboard.Theme = DashboardThemeRules.Normalize(dashboard.Theme);
            var applied = DashboardThemeApplier.Apply(dashboard, dashboard.Theme, request.CanvasId, request.CardIds);
            return Results.Ok(new { dashboard, applied });
        });

        // ------------------------------------------------------------ images

        api.MapPost("/dashboard-images", async (HttpRequest request, IBlobStore blobs) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest(new { error = "需要上传图片文件" });
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return Results.BadRequest(new { error = "图片为空" });
            if (file.Length > 12 * 1024 * 1024) return Results.BadRequest(new { error = "图片不能超过 12 MB" });

            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".webp"))
                return Results.BadRequest(new { error = "支持 PNG / JPG / GIF / WEBP" });

            var name = $"{DateTime.Now:yyyyMMddHHmmss}_{Guid.NewGuid().ToString("N")[..6]}{ext}";
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer);
            blobs.Write(BlobArea.Image, name, buffer.ToArray());
            if (!IsImage(blobs.LocalPath(BlobArea.Image, name)))
            {
                blobs.Delete(BlobArea.Image, name);
                return Results.BadRequest(new { error = "文件内容不是有效图片" });
            }
            return Results.Ok(new { name, url = "/api/images/" + name, size = file.Length });
        });

        api.MapGet("/images/{name}", (string name, IBlobStore blobs) =>
        {
            if (!FileNamePattern.IsMatch(name) || name.Contains("..")) return Results.NotFound();
            if (!blobs.Exists(BlobArea.Image, name)) return Results.NotFound();
            return Results.File(blobs.OpenRead(BlobArea.Image, name), ContentType(name));
        });

        // ------------------------------------------------------------ export

        api.MapGet("/dashboards/{id}/export", (string id, string? format, string? canvasId, string? all,
            TenantContext context, MetricEngine metrics, TableEngine tables, IConfiguration configuration,
            ParameterOptionsResolver parameterOptions, TenantAuthorization auth) =>
        {
            var dashboard = Find(context.Store, id);
            if (dashboard is null) return Results.NotFound(new { error = "报告不存在" });
            if (auth.GuardDefinition(dashboard) is { } denied) return denied;

            var kind = (format ?? "html").Trim().ToLowerInvariant();
            if (kind is not ("html" or "pdf" or "png"))
                return Results.BadRequest(new { error = "只支持 html / pdf / png" });

            var exportAll = all is not null && (all == "1" || all.Equals("true", StringComparison.OrdinalIgnoreCase));
            if (exportAll && kind is "pdf" or "png")
                return Results.BadRequest(new { error = "PDF / 图片一次导出一张画布，请先选择画布或关闭「全部画布」" });

            var allCanvases = dashboard.Canvases ?? new List<DashboardCanvas>();
            var canvases = exportAll
                ? allCanvases.ToList()
                : new List<DashboardCanvas>
                {
                    allCanvases.FirstOrDefault(c => string.Equals(c.Id, canvasId, StringComparison.OrdinalIgnoreCase))
                    ?? dashboard.StartCanvas
                    ?? new DashboardCanvas { Id = "empty", Name = "空白画布" }
                };
            if (canvases.Count == 0) canvases.Add(new DashboardCanvas { Id = "empty", Name = "空白画布" });

            var evaluator = new DashboardEvaluator(context.Store, metrics, tables, parameterOptions,
                context.Tenant?.Id);
            var data = new Dictionary<string, Dictionary<string, DashboardCardData>>(StringComparer.OrdinalIgnoreCase);
            using (var db = new DuckDbSession())
            {
                foreach (var canvas in canvases)
                    data[canvas.Id] = evaluator.Evaluate(dashboard, canvas, db);
            }

            var images = LoadImages(context.Blobs, canvases);
            var html = DashboardHtmlRenderer.Render(dashboard, canvases,
                (canvas, card) => data.TryGetValue(canvas.Id, out var cards) && cards.TryGetValue(card.Id, out var cardData)
                    ? cardData
                    : null,
                images, navigation: canvases.Count > 1);

            var baseName = ApiEndpoints.SafeFileName(dashboard.Name);
            if (kind == "html")
                return Results.File(Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8", $"{baseName}.html");

            var temp = Path.Combine(context.Paths.TempDir, $"dash_{Guid.NewGuid():N}.html");
            try
            {
                File.WriteAllText(temp, html, new UTF8Encoding(false));

                var timeout = configuration.GetValue("Pdf:TimeoutSeconds", 120);

                if (kind == "png")
                {
                    var png = HtmlPdfConverter.ToPng(temp,
                        (int)Math.Round(dashboard.Width <= 0 ? 1280 : dashboard.Width),
                        (int)Math.Round(dashboard.Height <= 0 ? 720 : dashboard.Height),
                        timeout, out var pngError);
                    if (png.Length == 0)
                        return Results.Json(new { error = pngError ?? "导出图片失败" },
                            statusCode: StatusCodes.Status503ServiceUnavailable);
                    return Results.File(png, "image/png", $"{baseName}.png");
                }

                var bytes = HtmlPdfConverter.ToPdf(temp, timeout, out var error);
                if (bytes.Length == 0)
                    return Results.Json(new
                    {
                        error = error ?? "PDF 转换失败"
                    }, statusCode: StatusCodes.Status503ServiceUnavailable);
                return Results.File(bytes, "application/pdf", $"{baseName}.pdf");
            }
            finally
            {
                try { File.Delete(temp); } catch { }
            }
        });
    }

    // ------------------------------------------------------------ helpers

    private static DashboardDefinition? Find(ReportStore store, string id) =>
        store.Dashboards.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>A restricted member may only bind cards to metrics / tables inside its project scopes.</summary>
    private static IResult? GuardReferences(DashboardDefinition dashboard, ReportStore store, TenantAuthorization auth)
    {
        if (!auth.HasProjectRestrictions) return null;
        foreach (var card in (dashboard.Canvases ?? new List<DashboardCanvas>())
                     .SelectMany(canvas => canvas.Cards ?? new List<DashboardCard>()))
        {
            var metricIds = new List<string?> { card.MetricId };
            metricIds.AddRange(card.MetricIds ?? new List<string>());
            metricIds.AddRange((card.Placeholders ?? new List<DashboardTextPlaceholder>())
                .Select(placeholder => placeholder.MetricId));
            foreach (var id in metricIds.Where(id => !string.IsNullOrWhiteSpace(id))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var metric = store.FindDefinition(DefinitionKind.Metric, id);
                if (metric is not null && auth.GuardDefinition(metric, "无权引用该项目或文件夹中的度量值。") is { } denied)
                    return denied;
            }
            if (!string.IsNullOrWhiteSpace(card.TableId))
            {
                var table = store.FindDefinition(DefinitionKind.Table, card.TableId);
                if (table is not null && auth.GuardDefinition(table, "无权引用该项目或文件夹中的表格。") is { } tableDenied)
                    return tableDenied;
            }
            if (!string.IsNullOrWhiteSpace(card.TableLayoutId))
            {
                var layout = store.FindDefinition(DefinitionKind.TableLayout, card.TableLayoutId);
                if (layout is not null && auth.GuardDefinition(layout, "无权引用该项目或文件夹中的表格布局。") is { } layoutDenied)
                    return layoutDenied;
            }
        }
        return null;
    }

    private static List<string>? ParseCards(string? cards) =>
        string.IsNullOrWhiteSpace(cards)
            ? null
            : cards.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

    /// <summary>A cross filter needs a card, a field and at least one value; anything else is ignored.</summary>
    /// <summary>GET carries repeated picks as a comma-separated list.</summary>
    private static List<string>? SplitValues(string? values) => string.IsNullOrWhiteSpace(values)
        ? null
        : values.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    internal static DashboardCrossFilter? ParseCrossFilter(string? cardId, string? field, string? value,
        IReadOnlyList<string>? values = null)
    {
        if (string.IsNullOrWhiteSpace(cardId) || string.IsNullOrWhiteSpace(field)) return null;

        var picked = (values ?? new List<string>())
            .Select(item => (item ?? "").Trim())
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToList();
        if (picked.Count == 0 && !string.IsNullOrWhiteSpace(value)) picked.Add(value.Trim());
        if (picked.Count == 0) return null;

        return new DashboardCrossFilter(cardId.Trim(), field.Trim(), picked);
    }

    internal static IResult Evaluate(DashboardDefinition dashboard, string? canvasId, ReportStore store,
        MetricEngine metrics, TableEngine tables, ParameterOptionsResolver parameterOptions,
        IReadOnlyCollection<string>? cardIds = null, bool refresh = false, string? cacheScope = null,
        DashboardCrossFilter? crossFilter = null)
    {
        var canvases = dashboard.Canvases ?? new List<DashboardCanvas>();
        var canvas = canvases.FirstOrDefault(c =>
                         string.Equals(c.Id, canvasId, StringComparison.OrdinalIgnoreCase))
                     ?? dashboard.StartCanvas;
        if (canvas is null)
            return Results.Ok(new { canvasId = "", cards = new Dictionary<string, DashboardCardData>() });

        using var db = new DuckDbSession();
        var evaluator = new DashboardEvaluator(store, metrics, tables, parameterOptions, cacheScope);
        var cards = evaluator.Evaluate(dashboard, canvas, db, cardIds, refresh, crossFilter);
        return Results.Ok(new
        {
            canvasId = canvas.Id,
            cards,
            dependencies = DashboardDependencies.Build(store, dashboard),
            evaluatedAt = DateTime.Now
        });
    }

    private static Dictionary<string, string> LoadImages(IBlobStore blobs, IEnumerable<DashboardCanvas> canvases)
    {
        var images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in canvases
                     .SelectMany(c => c.Cards)
                     .Where(c => string.Equals(c.Type, "image", StringComparison.OrdinalIgnoreCase))
                     .Select(c => (c.ImageName ?? "").Trim())
                     .Where(n => n.Length > 0)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!FileNamePattern.IsMatch(name) || name.Contains("..")) continue;
            if (!blobs.Exists(BlobArea.Image, name)) continue;
            try
            {
                images[name] = $"data:{ContentType(name)};base64,{Convert.ToBase64String(blobs.ReadAll(BlobArea.Image, name))}";
            }
            catch
            {
                // A missing/unreadable image leaves the card with its placeholder.
            }
        }
        return images;
    }

    private static string ContentType(string name) =>
        Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => "image/jpeg"
        };

    private static bool IsImage(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> head = stackalloc byte[12];
            var read = stream.Read(head);
            if (read >= 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47) return true;
            if (read >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF) return true;
            if (read >= 6 && head[0] == 'G' && head[1] == 'I' && head[2] == 'F') return true;
            if (read >= 12 && head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F' &&
                head[8] == 'W' && head[9] == 'E' && head[10] == 'B' && head[11] == 'P') return true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static string? ValidateAndNormalize(DashboardDefinition dashboard)
    {
        if (!IdPattern.IsMatch(dashboard.Id ?? ""))
            return "报告 ID 只能包含字母、数字、下划线和短横线（1-64 位）";
        if (string.IsNullOrWhiteSpace(dashboard.Name)) return "请填写报告名称";

        dashboard.Name = dashboard.Name.Trim();
        dashboard.Project = ProjectDefaults.Normalize(dashboard.Project);
        dashboard.Description = string.IsNullOrWhiteSpace(dashboard.Description) ? null : dashboard.Description.Trim();
        dashboard.Width = Math.Clamp(Finite(dashboard.Width, 1280), 320, 4000);
        dashboard.Height = Math.Clamp(Finite(dashboard.Height, 800), 240, 4000);
        dashboard.Unit = string.Equals((dashboard.Unit ?? "").Trim(), "mm", StringComparison.OrdinalIgnoreCase) ? "mm" : "px";
        var guideIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var guides = new List<DashboardGuide>();
        foreach (var guide in dashboard.Guides ?? new List<DashboardGuide>())
        {
            if (guide is null) continue;
            var orientation = (guide.Orientation ?? "").Trim().ToLowerInvariant();
            if (orientation is not ("vertical" or "horizontal")) continue;
            var guideId = (guide.Id ?? "").Trim();
            if (!IdPattern.IsMatch(guideId) || !guideIds.Add(guideId))
                guideId = UniqueId("guide", guideIds);
            var limit = orientation == "vertical" ? dashboard.Width : dashboard.Height;
            guides.Add(new DashboardGuide
            {
                Id = guideId,
                Orientation = orientation,
                Position = Math.Clamp(Finite(guide.Position, 0), 0, limit)
            });
            if (guides.Count >= 100) break;
        }
        dashboard.Guides = guides;
        dashboard.Background = NormalizeColor(dashboard.Background, "#eef2f6");
        dashboard.BackgroundMode = NormalizeColorMode(dashboard.BackgroundMode);
        dashboard.Theme = DashboardThemeRules.Normalize(dashboard.Theme);
        dashboard.Params = (dashboard.Params ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
            .Take(30)
            .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value ?? "",
                StringComparer.OrdinalIgnoreCase);

        dashboard.Canvases ??= new List<DashboardCanvas>();
        if (dashboard.Canvases.Count == 0)
            dashboard.Canvases.Add(new DashboardCanvas { Id = NewId("canvas"), Name = "画布 1", IsStart = true });

        var canvasIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cardIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var canvas in dashboard.Canvases)
        {
            if (!IdPattern.IsMatch(canvas.Id ?? "") || !canvasIds.Add(canvas.Id!))
                canvas.Id = UniqueId("canvas", canvasIds);
            canvas.Name = string.IsNullOrWhiteSpace(canvas.Name) ? "未命名画布" : canvas.Name.Trim();
            canvas.Description = string.IsNullOrWhiteSpace(canvas.Description) ? null : canvas.Description.Trim();
            canvas.Cards ??= new List<DashboardCard>();

            foreach (var card in canvas.Cards)
            {
                if (!IdPattern.IsMatch(card.Id ?? "") || !cardIds.Add(card.Id!))
                    card.Id = UniqueId("card", cardIds);

                card.Type = CardTypes.Contains((card.Type ?? "").ToLowerInvariant())
                    ? card.Type!.ToLowerInvariant()
                    : "text";
                card.Title = (card.Title ?? "").Trim();
                card.TitleAlign = NormalizeAlign(card.TitleAlign);
                card.X = Finite(card.X, 0);
                card.Y = Finite(card.Y, 0);
                card.W = Math.Clamp(Finite(card.W, 300), 60, dashboard.Width);
                card.H = Math.Clamp(Finite(card.H, 180), 40, dashboard.Height);
                card.Z = Math.Max(card.Z, 0);
                card.MaxRows = Math.Clamp(card.MaxRows ?? 20, 1, 200);
                card.StartRow = Math.Clamp(card.StartRow, 1, 1_000_000);
                card.FontSize = Math.Clamp(Finite(card.FontSize, 15), 8, 96);
                card.ValueSize = Math.Clamp(Finite(card.ValueSize, 42), 12, 200);
                card.CornerRadius = Math.Clamp(Finite(card.CornerRadius, 10), 0, 48);
                card.Padding = Math.Clamp(Finite(card.Padding, 16), 0, 64);
                card.Background = NormalizeColor(card.Background, "#ffffff");
                card.BackgroundMode = NormalizeColorMode(card.BackgroundMode);
                card.BorderMode = NormalizeColorMode(card.BorderMode);
                card.TextColorMode = NormalizeColorMode(card.TextColorMode);
                card.FontFamily = NormalizeFontFamily(card.FontFamily);
                card.BorderColor = string.IsNullOrWhiteSpace(card.BorderColor) ? null : NormalizeColor(card.BorderColor, "#e5e7eb");
                card.Color = NormalizeColor(card.Color, "#111827");
                card.ChartColor = string.IsNullOrWhiteSpace(card.ChartColor) ? null : NormalizeColor(card.ChartColor, "#0d9488");
                card.SeriesColors = (card.SeriesColors ?? new List<string>())
                    .Take(12)
                    .Select(color => string.IsNullOrWhiteSpace(color) ? "" : NormalizeColor(color, ""))
                    .ToList();
                while (card.SeriesColors.Count > 0 && card.SeriesColors[^1].Length == 0)
                    card.SeriesColors.RemoveAt(card.SeriesColors.Count - 1);
                card.ChartType = ReportStudio.Charts.ChartRegistry.Normalize(card.ChartType);
                card.XAxisSkip = Math.Clamp(card.XAxisSkip, 0, 999);
                card.Align = NormalizeAlign(card.Align);
                card.LegendPosition = NormalizeLegendPosition(card.LegendPosition);
                card.LegendOffset = Math.Clamp(Finite(card.LegendOffset, 6), 0, ReportStudio.Dashboards.LegendOffsetParser.MaxOffset);
                card.LegendOffsetSpec = ReportStudio.Dashboards.LegendOffsetParser.Normalize(card.LegendOffsetSpec);
                card.HiddenColumns = (card.HiddenColumns ?? new List<string>())
                    .Select(name => (name ?? "").Trim())
                    .Where(name => name.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(200)
                    .ToList();
                card.CellAlign = NormalizeAlign(card.CellAlign);
                card.TableLayoutId = string.IsNullOrWhiteSpace(card.TableLayoutId) ? null : card.TableLayoutId.Trim();
                card.Fit = (card.Fit ?? "").ToLowerInvariant() == "contain" ? "contain" : "cover";
                card.Format = string.IsNullOrWhiteSpace(card.Format) ? null : card.Format.Trim();
                card.Prefix = string.IsNullOrWhiteSpace(card.Prefix) ? null : card.Prefix;
                card.Suffix = string.IsNullOrWhiteSpace(card.Suffix) ? null : card.Suffix;
                card.Text = card.Text ?? "";
                card.ImageName = string.IsNullOrWhiteSpace(card.ImageName) ? null : card.ImageName.Trim();
                card.LinkCanvasId = string.IsNullOrWhiteSpace(card.LinkCanvasId) ? null : card.LinkCanvasId.Trim();
                card.XColumn = string.IsNullOrWhiteSpace(card.XColumn) ? null : card.XColumn.Trim();
                card.YColumn = string.IsNullOrWhiteSpace(card.YColumn) ? null : card.YColumn.Trim();
                card.SizeColumn = string.IsNullOrWhiteSpace(card.SizeColumn) ? null : card.SizeColumn.Trim();
                card.LabelColumn = string.IsNullOrWhiteSpace(card.LabelColumn) ? null : card.LabelColumn.Trim();
                card.CategoryColumn = string.IsNullOrWhiteSpace(card.CategoryColumn) ? null : card.CategoryColumn.Trim();
                card.ValueColumn = string.IsNullOrWhiteSpace(card.ValueColumn) ? null : card.ValueColumn.Trim();
                card.MetricIds = (card.MetricIds ?? new List<string>())
                    .Select(item => (item ?? "").Trim())
                    .Where(item => item.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(12)
                    .ToList();
                card.ValueColumns = (card.ValueColumns ?? new List<string>())
                    .Select(item => (item ?? "").Trim())
                    .Where(item => item.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(12)
                    .ToList();
                card.ParamName = string.IsNullOrWhiteSpace(card.ParamName) ? null : card.ParamName.Trim();
                card.ParamLabel = string.IsNullOrWhiteSpace(card.ParamLabel) ? null : card.ParamLabel.Trim();
                card.ParamInput = (card.ParamInput ?? "").Trim().ToLowerInvariant() is "select" or "date" or "number" or "bool"
                    ? card.ParamInput!.Trim().ToLowerInvariant()
                    : "text";
                card.ParamOptions = (card.ParamOptions ?? new List<string>())
                    .Select(option => (option ?? "").Trim())
                    .Where(option => option.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(50)
                    .ToList();
                card.ParamDefault = string.IsNullOrWhiteSpace(card.ParamDefault) ? null : card.ParamDefault.Trim();

                // Text placeholders: keep valid {{key}} tokens only, deduplicate keys.
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var placeholders = new List<DashboardTextPlaceholder>();
                foreach (var placeholder in card.Placeholders ?? new List<DashboardTextPlaceholder>())
                {
                    var key = (placeholder.Key ?? "").Trim();
                    if (!PlaceholderKey.IsMatch(key) || !keys.Add(key)) continue;
                    placeholders.Add(new DashboardTextPlaceholder
                    {
                        Key = key,
                        MetricId = string.IsNullOrWhiteSpace(placeholder.MetricId) ? null : placeholder.MetricId.Trim(),
                        Format = string.IsNullOrWhiteSpace(placeholder.Format) ? null : placeholder.Format.Trim(),
                        Prefix = string.IsNullOrWhiteSpace(placeholder.Prefix) ? null : placeholder.Prefix,
                        Suffix = string.IsNullOrWhiteSpace(placeholder.Suffix) ? null : placeholder.Suffix
                    });
                    if (placeholders.Count >= 30) break;
                }
                card.Placeholders = placeholders;
            }
        }

        // Exactly one start canvas, and links must point to a real canvas.
        var start = dashboard.Canvases.FirstOrDefault(c => c.IsStart) ?? dashboard.Canvases[0];
        foreach (var canvas in dashboard.Canvases) canvas.IsStart = ReferenceEquals(canvas, start);
        foreach (var card in dashboard.Canvases.SelectMany(c => c.Cards))
        {
            if (card.LinkCanvasId is not null &&
                !dashboard.Canvases.Any(c => string.Equals(c.Id, card.LinkCanvasId, StringComparison.OrdinalIgnoreCase)))
                card.LinkCanvasId = null;
        }

        return null;
    }

    private static double Finite(double value, double fallback) =>
        double.IsFinite(value) ? value : fallback;

    private static string NewId(string prefix) => prefix + "_" + Guid.NewGuid().ToString("N")[..8];

    private static string UniqueId(string prefix, HashSet<string> used)
    {
        string id;
        do { id = NewId(prefix); } while (!used.Add(id));
        return id;
    }

    private static string NormalizeAlign(string? value)
    {
        var align = (value ?? "").Trim().ToLowerInvariant();
        return align is "center" or "right" ? align : "left";
    }

    private static string NormalizeLegendPosition(string? value)
    {
        var position = (value ?? "").Trim().ToLowerInvariant();
        return position is "top" or "right" or "bottom" or "left" ? position : "auto";
    }

    private static string? NormalizeColorMode(string? value)
    {
        var mode = (value ?? "").Trim().ToLowerInvariant();
        return mode is "theme" or "primary" or "custom" ? mode : null;
    }

    private static string NormalizeFontFamily(string? value)
    {
        var family = (value ?? "").Trim().ToLowerInvariant();
        return family is "sans" or "serif" or "kai" or "mono" ? family : "";
    }

    private static string NormalizeColor(string? value, string fallback)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0 || text.Length > 40) return fallback;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch) || ch is '#' or '(' or ')' or ',' or '.' or '%' or ' ' or '-' or '+')
                continue;
            return fallback;
        }
        return text;
    }
}
