using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ReportStudio.BiAgent;

public static class BiAgentInfo
{
    public const string Name = "ReportStudio BI Agent";
    public const string Version = "0.1.0";
}

/// <summary>
/// Local HTTP + SSE API consumed by the Tauri desktop shell. Binds 127.0.0.1 only, requires the
/// per-launch bearer token on every /api request, and announces the bound port on stdout as
/// <c>BIAGENT_READY {json}</c> so the Rust host can hand it to the webview.
/// </summary>
public sealed class BiAgentServerHandle : IAsyncDisposable
{
    public int Port { get; init; }
    public string Address { get; init; } = "";
    public string Token { get; init; } = "";
    public string Workspace { get; init; } = "";
    public WebApplication App { get; init; } = null!;

    public async ValueTask DisposeAsync()
    {
        try { await App.StopAsync(TimeSpan.FromSeconds(3)); } catch { /* best effort */ }
        try { await App.DisposeAsync(); } catch { /* best effort */ }
    }
}

public static class BiAgentServer
{
    /// <summary>Starts the local API on 127.0.0.1 and returns the bound port (for the Tauri host handshake and tests).</summary>
    public static async Task<BiAgentServerHandle> StartAsync(BiAgentHost host, int port, string token,
        bool devCors = false, CancellationToken cancellationToken = default)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseSetting("urls", "");
        builder.WebHost.ConfigureKestrel(options => options.Listen(System.Net.IPAddress.Loopback, port));
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.PropertyNameCaseInsensitive = true;
            options.SerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        });
        builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
            .SetIsOriginAllowed(origin => IsAllowedOrigin(origin, devCors))
            .AllowAnyHeader()
            .AllowAnyMethod()));

        var app = builder.Build();
        app.UseCors();

        if (!string.IsNullOrEmpty(token))
        {
            var expected = Encoding.UTF8.GetBytes(token);
            app.Use(async (context, next) =>
            {
                if (!context.Request.Path.StartsWithSegments("/api"))
                {
                    await next();
                    return;
                }
                var header = context.Request.Headers.Authorization.ToString();
                var provided = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? header["Bearer ".Length..].Trim()
                    : "";
                if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided), expected))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(new { error = "未授权：缺少或错误的访问令牌。" });
                    return;
                }
                await next();
            });
        }

        MapApi(app, host);
        await app.StartAsync(cancellationToken);

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()
                          ?.Addresses.FirstOrDefault()
                      ?? $"http://127.0.0.1:{port}";
        return new BiAgentServerHandle
        {
            Port = new Uri(address).Port,
            Address = address,
            Token = token,
            Workspace = host.Root,
            App = app
        };
    }

    /// <summary>
    /// Serves until shutdown and writes the <c>BIAGENT_READY {json}</c> handshake line to stdout, which
    /// the Tauri host reads to learn the bound port and bearer token.
    /// </summary>
    public static async Task RunAsync(BiAgentHost host, int port, string token, bool devCors = false,
        CancellationToken cancellationToken = default)
    {
        await using var handle = await StartAsync(host, port, token, devCors, cancellationToken);
        var handshake = JsonSerializer.Serialize(new
        {
            ready = true,
            name = BiAgentInfo.Name,
            version = BiAgentInfo.Version,
            port = handle.Port,
            token,
            workspace = host.Root
        }, ToolJson.Options);
        Console.Out.WriteLine("BIAGENT_READY " + handshake);
        Console.Out.Flush();
        await handle.App.WaitForShutdownAsync(cancellationToken);
    }

    private static bool IsAllowedOrigin(string? origin, bool devCors)
    {
        if (string.IsNullOrEmpty(origin)) return false;
        if (origin is "tauri://localhost" or "http://tauri.localhost" or "https://tauri.localhost") return true;
        if (!devCors) return false;
        return origin.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase) ||
               origin.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase);
    }

    private static IResult Fail(string message, int status = 400) =>
        Results.Json(new { error = message }, statusCode: status);

    private static async Task<IResult> Guard(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (InvalidOperationException ex)
        {
            return Fail(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return Fail(ex.Message);
        }
        catch (FileNotFoundException ex)
        {
            return Fail(ex.Message);
        }
        catch (System.Text.Json.JsonException ex)
        {
            return Fail("请求内容不是合法 JSON：" + ex.Message);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message, 500);
        }
    }

    private static void MapApi(WebApplication app, BiAgentHost host)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/health", () =>
        {
            var settings = host.GetSettings();
            return Results.Ok(new
            {
                name = BiAgentInfo.Name,
                version = BiAgentInfo.Version,
                workspace = host.Root,
                configured = settings.Configured,
                embeddingConfigured = settings.EmbeddingConfigured,
                autonomy = settings.Autonomy,
                formats = settings.Formats
            });
        });

        api.MapGet("/settings", () => Results.Ok(host.GetSettings()));

        api.MapPut("/settings", (BiSettingsUpdate update) => Guard(() =>
            Task.FromResult(Results.Ok(host.UpdateSettings(update)))));

        api.MapPost("/settings/test-model", async (CancellationToken ct) =>
            Results.Ok(await host.TestModelAsync(ct)));

        api.MapPost("/settings/test-embedding", async (CancellationToken ct) =>
            Results.Ok(await host.TestEmbeddingAsync(ct)));

        // ---------------- connections ----------------

        api.MapGet("/connections", () => Results.Ok(host.ListConnections()));

        api.MapPost("/connections", (BiConnectionInput input) => Guard(() =>
            Task.FromResult(Results.Ok(host.SaveConnection(input)))));

        api.MapDelete("/connections/{id}", (string id) => Guard(() =>
            Task.FromResult(Results.Ok(new { ok = host.DeleteConnection(id) }))));

        api.MapPost("/connections/test", async (BiConnectionInput input, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await host.TestConnectionAsync(
                    string.IsNullOrWhiteSpace(input.Id) ? null : input.Id, input, ct));
            }
            catch (Exception ex)
            {
                return Results.Ok(new BiConnectionTestResult { Ok = false, Message = ex.Message });
            }
        });

        // ---------------- knowledge ----------------

        api.MapGet("/knowledge", () => Results.Ok(host.GetKnowledge()));

        // Accepts either the local JSON form ({ "paths": [...] }) or multipart/form-data uploads
        // (field name "files", used by the desktop enterprise shell and the enterprise server).
        api.MapPost("/knowledge/files", async (HttpContext context, CancellationToken ct) =>
        {
            if (context.Request.HasFormContentType)
            {
                IFormCollection form;
                try
                {
                    form = await context.Request.ReadFormAsync(ct);
                }
                catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException or IOException)
                {
                    return Fail("上传内容不是合法的 multipart 表单：" + ex.Message);
                }
                var uploads = new List<BiKnowledgeUpload>();
                var skipped = new List<string>();
                foreach (var file in form.Files)
                {
                    if (file.Length <= 0) continue;
                    var safeName = Path.GetFileName((file.FileName ?? "").Replace('\\', '/')).Trim();
                    if (safeName.Length == 0) continue;
                    if (file.Length > KnowledgeExtractor.MaxFileBytes)
                    {
                        skipped.Add(safeName + "（超过 " + (KnowledgeExtractor.MaxFileBytes / (1024 * 1024)) + "MB 上限）");
                        continue;
                    }
                    await using var buffer = new MemoryStream();
                    await file.CopyToAsync(buffer, ct);
                    uploads.Add(new BiKnowledgeUpload { Name = safeName, Content = buffer.ToArray() });
                }
                var result = host.AddKnowledgeUploads(uploads);
                skipped.AddRange(result.Skipped);
                return Results.Ok(new { added = result.Added, count = result.Count, skipped });
            }

            KnowledgeAddRequest? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<KnowledgeAddRequest>(ToolJson.Options, ct);
            }
            catch (JsonException ex)
            {
                return Fail("请求内容不是合法 JSON：" + ex.Message);
            }
            return await Guard(() => Task.FromResult(Results.Ok(host.AddKnowledgePaths(request?.Paths ?? new List<string>()))));
        });

        api.MapPost("/knowledge/reindex", (KnowledgeReindexRequest? request) =>
            Results.Ok(host.StartReindex(request?.Force == true)));

        api.MapDelete("/knowledge/document", (string path) => Guard(() =>
            Task.FromResult(Results.Ok(new { ok = host.DeleteKnowledgeDocument(path) }))));

        // ---------------- sessions ----------------

        api.MapGet("/sessions", () => Results.Ok(host.ListSessions()));

        api.MapGet("/sessions/{id}", (string id) =>
        {
            var session = host.GetSession(id);
            return session is null ? Fail("会话不存在。", 404) : Results.Ok(session);
        });

        // ---------------- runs ----------------

        api.MapPost("/runs", (BiRunStartRequest request) => Guard(() =>
            Task.FromResult(Results.Ok(host.StartRun(request)))));

        api.MapGet("/runs", (int? limit) => Results.Ok(host.ListRuns(limit ?? 50)));

        api.MapGet("/runs/{id}", (string id) =>
        {
            try { return Results.Ok(host.GetRun(id)); }
            catch (InvalidOperationException ex) { return Fail(ex.Message, 404); }
        });

        api.MapPost("/runs/{id}/confirm", (string id, PlanConfirmRequest request) =>
        {
            var ok = host.ConfirmPlan(id, request.Approved, request.Feedback);
            return ok ? Results.Ok(new { ok = true }) : Fail("当前运行不在等待计划确认状态。", 409);
        });

        api.MapPost("/runs/{id}/cancel", (string id) =>
        {
            var ok = host.CancelRun(id);
            return ok ? Results.Ok(new { ok = true }) : Fail("运行不存在。", 404);
        });

        api.MapGet("/runs/{id}/events", async (HttpContext context, string id, long? after, CancellationToken ct) =>
        {
            // Resume support: Last-Event-ID header (browser EventSource reconnect) or ?after=<seq>.
            var afterSeq = after.GetValueOrDefault();
            var header = context.Request.Headers["Last-Event-ID"].ToString();
            if (long.TryParse(header, out var headerSeq) && headerSeq > afterSeq) afterSeq = headerSeq;

            context.Response.Headers.ContentType = "text/event-stream; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache,no-transform";
            context.Response.Headers["X-Accel-Buffering"] = "no";
            await context.Response.WriteAsync(": connected\n\n", ct);
            await context.Response.Body.FlushAsync(ct);
            await foreach (var item in host.StreamEventsAsync(id, afterSeq, ct))
            {
                if (item.Type == "ping")
                {
                    await context.Response.WriteAsync(": ping\n\n", ct);
                }
                else
                {
                    var payload = JsonSerializer.Serialize(new
                    {
                        seq = item.Seq,
                        type = item.Type,
                        data = item.Data,
                        at = item.At
                    }, ToolJson.Options);
                    await context.Response.WriteAsync($"id: {item.Seq}\nevent: {item.Type}\ndata: {payload}\n\n", ct);
                }
                await context.Response.Body.FlushAsync(ct);
            }
        });

        api.MapGet("/runs/{id}/files/{name}", (string id, string name, bool? download) =>
        {
            if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.Contains(".."))
                return Fail("文件名不合法。");
            var runDir = Path.Combine(host.Root, "output", id);
            var full = Path.Combine(runDir, name);
            if (!File.Exists(full)) return Fail("文件不存在。", 404);
            var contentType = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".html" => "text/html; charset=utf-8",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                ".pdf" => "application/pdf",
                ".json" => "application/json; charset=utf-8",
                ".png" => "image/png",
                _ => "application/octet-stream"
            };
            return download == true
                ? Results.File(full, contentType, name)
                : Results.File(full, contentType);
        });
    }
}

public sealed class KnowledgeAddRequest
{
    public List<string>? Paths { get; set; }
}

public sealed class KnowledgeReindexRequest
{
    public bool? Force { get; set; }
}

public sealed class PlanConfirmRequest
{
    public bool Approved { get; set; }
    public string? Feedback { get; set; }
}
