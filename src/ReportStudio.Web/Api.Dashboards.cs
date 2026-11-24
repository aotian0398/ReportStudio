using System.Text;
using System.Text.RegularExpressions;
using ReportStudio.Data;
using ReportStudio.Dashboards;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Storage;
using ReportStudio.Tables;

namespace ReportStudio;

public sealed class DashboardDataRequest
{
    public DashboardDefinition Dashboard { get; set; } = new();
    public string? CanvasId { get; set; }
}

public static class DashboardApi
{
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    private static readonly Regex FileNamePattern = new("^[A-Za-z0-9_.-]{1,100}$", RegexOptions.Compiled);
    private static readonly string[] CardTypes = { "metric", "chart", "table", "text", "image" };
    private static readonly string[] ChartTypes = { "bar", "barh", "line", "area", "pie", "donut", "scatter", "bubble" };
    private static readonly Regex PlaceholderKey = new("^[A-Za-z0-9_.-]{1,40}$", RegexOptions.Compiled);

    public static void MapDashboardApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // ------------------------------------------------------------ CRUD

        api.MapGet("/dashboards", (ReportStore store) => Results.Ok(store.Dashboards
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
                d.UpdatedAt,
                canvasCount = d.Canvases?.Count ?? 0,
                canvases = (d.Canvases ?? new List<DashboardCanvas>()).Select(c => new { c.Id, c.Name, c.IsStart }),
                cardCount = (d.Canvases ?? new List<DashboardCanvas>()).Sum(c => c.Cards?.Count ?? 0)
            })));

        api.MapGet("/dashboards/{id}", (string id, ReportStore store) =>
        {
            var dashboard = Find(store, id);
            return dashboard is null ? Results.NotFound(new { error = "看板不存在" }) : Results.Ok(dashboard);
        });

        api.MapPost("/dashboards", async (DashboardDefinition input, ReportStore store) =>
        {
            var error = ValidateAndNormalize(input);
            if (error is not null) return Results.BadRequest(new { error });

            input.UpdatedAt = DateTime.Now;
            await store.MutateAsync(() =>
            {
                var index = store.Dashboards.FindIndex(d => string.Equals(d.Id, input.Id, StringComparison.OrdinalIgnoreCase));
                if (index < 0) store.Dashboards.Add(input);
                else store.Dashboards[index] = input;
            });
            return Results.Ok(input);
        });

        api.MapDelete("/dashboards/{id}", async (string id, ReportStore store, AppPaths paths) =>
        {
            var dashboard = Find(store, id);
            if (dashboard is null) return Results.NotFound();

            var images = (dashboard.Canvases ?? new List<DashboardCanvas>())
                .SelectMany(c => c.Cards ?? new List<DashboardCard>())
                .Where(c => string.Equals(c.Type, "image", StringComparison.OrdinalIgnoreCase))
                .Select(c => (c.ImageName ?? "").Trim())
                .Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var count = 0;
            await store.MutateAsync(() => count = store.Dashboards.RemoveAll(d => d.Id == id));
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
                try { File.Delete(Path.Combine(paths.ImagesDir, name)); } catch { }
            }

            return Results.Ok(new { removed = count });
        });

        // ------------------------------------------------------------ data

        api.MapGet("/dashboards/{id}/data", (string id, string? canvasId, TenantContext context,
            MetricEngine metrics, TableEngine tables) =>
        {
            var dashboard = Find(context.Store, id);
            if (dashboard is null) return Results.NotFound(new { error = "看板不存在" });
            return Evaluate(dashboard, canvasId, context.Store, metrics, tables);
        });

        // Evaluates an unsaved dashboard (designer refresh without saving first).
        api.MapPost("/dashboards/data", (DashboardDataRequest request, TenantContext context,
            MetricEngine metrics, TableEngine tables) =>
            Evaluate(request.Dashboard, request.CanvasId, context.Store, metrics, tables));

        // ------------------------------------------------------------ images

        api.MapPost("/dashboard-images", async (HttpRequest request, AppPaths paths) =>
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
            var dest = Path.Combine(paths.ImagesDir, name);
            await using (var stream = File.Create(dest)) await file.CopyToAsync(stream);
            if (!IsImage(dest))
            {
                try { File.Delete(dest); } catch { }
                return Results.BadRequest(new { error = "文件内容不是有效图片" });
            }
            return Results.Ok(new { name, url = "/api/images/" + name, size = file.Length });
        });

        api.MapGet("/images/{name}", (string name, AppPaths paths) =>
        {
            if (!FileNamePattern.IsMatch(name) || name.Contains("..")) return Results.NotFound();
            var path = Path.Combine(paths.ImagesDir, name);
            if (!File.Exists(path)) return Results.NotFound();
            return Results.File(path, ContentType(name));
        });

        // ------------------------------------------------------------ export

        api.MapGet("/dashboards/{id}/export", (string id, string? format, string? canvasId, string? all,
            TenantContext context, MetricEngine metrics, TableEngine tables, IConfiguration configuration) =>
        {
            var dashboard = Find(context.Store, id);
            if (dashboard is null) return Results.NotFound(new { error = "看板不存在" });

            var kind = (format ?? "html").Trim().ToLowerInvariant();
            if (kind is not ("html" or "pdf"))
                return Results.BadRequest(new { error = "只支持 html / pdf" });

            var exportAll = all is not null && (all == "1" || all.Equals("true", StringComparison.OrdinalIgnoreCase));
            if (exportAll && kind == "pdf")
                return Results.BadRequest(new { error = "PDF 一次导出一张画布，请先选择画布或关闭「全部画布」" });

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

            var evaluator = new DashboardEvaluator(context.Store, metrics, tables);
            var data = new Dictionary<string, Dictionary<string, DashboardCardData>>(StringComparer.OrdinalIgnoreCase);
            using (var db = new DuckDbSession())
            {
                foreach (var canvas in canvases)
                    data[canvas.Id] = evaluator.Evaluate(dashboard, canvas, db);
            }

            var images = LoadImages(context.Paths, canvases);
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

    private static IResult Evaluate(DashboardDefinition dashboard, string? canvasId, ReportStore store,
        MetricEngine metrics, TableEngine tables)
    {
        var canvases = dashboard.Canvases ?? new List<DashboardCanvas>();
        var canvas = canvases.FirstOrDefault(c =>
                         string.Equals(c.Id, canvasId, StringComparison.OrdinalIgnoreCase))
                     ?? dashboard.StartCanvas;
        if (canvas is null)
            return Results.Ok(new { canvasId = "", cards = new Dictionary<string, DashboardCardData>() });

        using var db = new DuckDbSession();
        var evaluator = new DashboardEvaluator(store, metrics, tables);
        var cards = evaluator.Evaluate(dashboard, canvas, db);
        return Results.Ok(new { canvasId = canvas.Id, cards, evaluatedAt = DateTime.Now });
    }

    private static Dictionary<string, string> LoadImages(AppPaths paths, IEnumerable<DashboardCanvas> canvases)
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
            var path = Path.Combine(paths.ImagesDir, name);
            if (!File.Exists(path)) continue;
            try
            {
                images[name] = $"data:{ContentType(name)};base64,{Convert.ToBase64String(File.ReadAllBytes(path))}";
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
            return "看板 ID 只能包含字母、数字、下划线和短横线（1-64 位）";
        if (string.IsNullOrWhiteSpace(dashboard.Name)) return "请填写看板名称";

        dashboard.Name = dashboard.Name.Trim();
        dashboard.Project = ProjectDefaults.Normalize(dashboard.Project);
        dashboard.Description = string.IsNullOrWhiteSpace(dashboard.Description) ? null : dashboard.Description.Trim();
        dashboard.Width = Math.Clamp(Finite(dashboard.Width, 1280), 320, 4000);
        dashboard.Height = Math.Clamp(Finite(dashboard.Height, 800), 240, 4000);
        dashboard.Background = NormalizeColor(dashboard.Background, "#eef2f6");
        dashboard.Params ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        dashboard.Canvases ??= new List<DashboardCanvas>();
        if (dashboard.Canvases.Count == 0)
            dashboard.Canvases.Add(new DashboardCanvas { Id = NewId("canvas"), Name = "画布 1", IsStart = true });

        var canvasIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cardIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var canvas in dashboard.Canvases)
        {
            if (!IdPattern.IsMatch(canvas.Id ?? "") || !canvasIds.Add(canvas.Id))
                canvas.Id = UniqueId("canvas", canvasIds);
            canvas.Name = string.IsNullOrWhiteSpace(canvas.Name) ? "未命名画布" : canvas.Name.Trim();
            canvas.Description = string.IsNullOrWhiteSpace(canvas.Description) ? null : canvas.Description.Trim();
            canvas.Cards ??= new List<DashboardCard>();

            foreach (var card in canvas.Cards)
            {
                if (!IdPattern.IsMatch(card.Id ?? "") || !cardIds.Add(card.Id))
                    card.Id = UniqueId("card", cardIds);

                card.Type = CardTypes.Contains((card.Type ?? "").ToLowerInvariant())
                    ? card.Type!.ToLowerInvariant()
                    : "text";
                card.Title = (card.Title ?? "").Trim();
                card.X = Finite(card.X, 0);
                card.Y = Finite(card.Y, 0);
                card.W = Math.Clamp(Finite(card.W, 300), 60, dashboard.Width);
                card.H = Math.Clamp(Finite(card.H, 180), 40, dashboard.Height);
                card.Z = Math.Max(card.Z, 0);
                card.MaxRows = Math.Clamp(card.MaxRows ?? 20, 1, 200);
                card.FontSize = Math.Clamp(Finite(card.FontSize, 15), 8, 96);
                card.ValueSize = Math.Clamp(Finite(card.ValueSize, 42), 12, 200);
                card.CornerRadius = Math.Clamp(Finite(card.CornerRadius, 10), 0, 48);
                card.Padding = Math.Clamp(Finite(card.Padding, 16), 0, 64);
                card.Background = NormalizeColor(card.Background, "#ffffff");
                card.BorderColor = string.IsNullOrWhiteSpace(card.BorderColor) ? null : NormalizeColor(card.BorderColor, "#e5e7eb");
                card.Color = NormalizeColor(card.Color, "#111827");
                card.ChartColor = string.IsNullOrWhiteSpace(card.ChartColor) ? null : NormalizeColor(card.ChartColor, "#0d9488");
                card.ChartType = ChartTypes.Contains((card.ChartType ?? "").ToLowerInvariant())
                    ? card.ChartType!.ToLowerInvariant()
                    : "bar";
                card.Align = (card.Align ?? "").ToLowerInvariant() is "center" or "right" ? card.Align!.ToLowerInvariant() : "left";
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
