using System.Diagnostics;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;
using ReportStudio;
using ReportStudio.Agent;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Features;
using ReportStudio.Metrics;
using ReportStudio.Rendering;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Storage.Persistence.Postgres;
using ReportStudio.Tables;
using ReportStudio.Tenancy;

var builder = WebApplication.CreateBuilder(args);

// `--export-openapi <path>` writes the OpenAPI document and exits, without touching storage or
// starting background workers. Used by CI to keep docs/openapi.json and the generated frontend
// types in sync with the endpoint code.
var exportOpenApiIndex = Array.IndexOf(args, "--export-openapi");
var exportOpenApiPath = exportOpenApiIndex >= 0 && exportOpenApiIndex + 1 < args.Length
    ? args[exportOpenApiIndex + 1]
    : null;
if (exportOpenApiPath is not null)
{
    builder.Configuration["Storage:Provider"] = "json";
    builder.Configuration["DataDir"] = Path.Combine(Path.GetTempPath(), "reportstudio-openapi-export");
    builder.Configuration["Schedules:WorkerEnabled"] = "false";
    builder.Configuration["Alerts:WorkerEnabled"] = "false";
    builder.Configuration["Extracts:PrewarmIntervalMinutes"] = "0";
    builder.Configuration["Tenancy:SelfSignupCreatesTenant"] = "false";
}

// ---------------------------------------------------------------- storage

var dataSetting = builder.Configuration["DataDir"] ?? "../../data";
var dataRoot = Path.IsPathRooted(dataSetting)
    ? dataSetting
    : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, dataSetting));

// Shared DataProtection key ring under DataDir: with Storage:Provider=postgres and a shared
// DataDir mount, every instance can decrypt cookies issued by any other instance.
var dataProtectionDir = Path.Combine(dataRoot, "system", "dataprotection-keys");
Directory.CreateDirectory(dataProtectionDir);
builder.Services.AddDataProtection()
    .SetApplicationName("ReportStudio")
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionDir));

// Tenants own their data; the registry migrates an existing single-tenant data/ folder on first run.
// Tenant metadata (tenants, hashed keys, memberships, platform accounts) can live in JSON files
// (default, single instance) or PostgreSQL (Storage:Provider=postgres) for multi-instance hosts.
var storageProvider = (builder.Configuration["Storage:Provider"] ?? "json").Trim().ToLowerInvariant();
PostgresDatabase? postgres = null;
ITenantRepository tenantRepository;
IPlatformUserRepository platformUserRepository;
if (storageProvider is "postgres" or "postgresql")
{
    var connectionString = builder.Configuration["Storage:Postgres:ConnectionString"]
                           ?? builder.Configuration.GetConnectionString("ReportStudio");
    if (string.IsNullOrWhiteSpace(connectionString))
        throw new InvalidOperationException(
            "Storage:Provider=postgres 需要配置 Storage:Postgres:ConnectionString（或 ConnectionStrings:ReportStudio）。");

    postgres = new PostgresDatabase(connectionString,
        builder.Configuration.GetValue("Storage:Postgres:AutoMigrate", true),
        builder.Configuration.GetValue("Storage:Postgres:CommandTimeoutSeconds", 15));
    tenantRepository = new PostgresTenantRepository(postgres);
    platformUserRepository = new PostgresPlatformUserRepository(postgres);
}
else
{
    tenantRepository = new JsonTenantRepository(Path.Combine(dataRoot, "system", "tenants.json"));
    platformUserRepository = new JsonPlatformUserRepository(Path.Combine(dataRoot, "system", "platform-users.json"));
}

ITenantStorage? tenantStorage = postgres is null ? null : new PostgresTenantStorage(postgres, dataRoot);

var tenants = new TenantRegistry(dataRoot, tenantRepository, tenantStorage);
var platformUsers = new PlatformUserStore(platformUserRepository);
// Upgrade path: users created before memberships existed join their DefaultTenantId.
tenants.EnsureMemberships(platformUsers.Users);
builder.Services.AddSingleton(tenants);
builder.Services.AddSingleton(platformUsers);
if (postgres is not null)
{
    builder.Services.AddSingleton(postgres);
    builder.Services.AddHostedService<StorageRefreshService>();
}
builder.Services.AddSingleton(new FileLinkService(tenants.SystemDir, builder.Configuration["Signing:Secret"]));

// Feature flags: catalog defaults + persisted runtime overrides.
IFeatureFlagRepository featureFlags = postgres is null
    ? new JsonFeatureFlagRepository(Path.Combine(dataRoot, "system", "features.json"))
    : new PostgresFeatureFlagRepository(postgres);
// Deployment defaults from the "Features" configuration section (appsettings.json / environment):
// { "Features": { "connectors.enterprise": true } }. An admin-API override persisted in the
// feature repository takes precedence over this value.
var configuredFeatures = builder.Configuration.GetSection("Features").GetChildren()
    .Select(section => (Key: section.Key, Raw: section.Value))
    .Where(item => !string.IsNullOrWhiteSpace(item.Key))
    .Select(item => (item.Key, Ok: bool.TryParse(item.Raw, out var value), Value: value))
    .Where(item => item.Ok)
    .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
    .ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.OrdinalIgnoreCase);
builder.Services.AddSingleton(new FeatureFlagService(featureFlags, configuredDefaults: configuredFeatures));

// One queue per process: an in-memory channel for a single instance, or claims on the
// render_job table so several instances share the work (FOR UPDATE SKIP LOCKED).
var queuePoll = TimeSpan.FromMilliseconds(Math.Clamp(builder.Configuration.GetValue("Storage:QueuePollMs", 500), 50, 60_000));
builder.Services.AddSingleton<IJobQueue>(_ => postgres is null
    ? new ChannelJobQueue()
    : new PostgresJobQueue(postgres, queuePoll));
// Publish the single-leader status for diagnostics and the sweep lock that makes sure only one
// instance fires a given schedule / alert / metric-snapshot occurrence.
builder.Services.AddSingleton(sp => new LeaderElection(postgres, sp.GetRequiredService<ILogger<LeaderElection>>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<LeaderElection>());
builder.Services.AddSingleton<ISweepLock>(_ => postgres is null
    ? new NullSweepLock()
    : new PostgresSweepLock(postgres));
builder.Services.AddSingleton<RenderWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RenderWorker>());
builder.Services.AddHostedService<CleanupService>();
builder.Services.AddHostedService<QueueMonitorService>();
builder.Services.AddHostedService<ReportStudio.Scheduling.ScheduleWorker>();
builder.Services.AddHostedService<ReportStudio.Scheduling.AlertWorker>();
builder.Services.AddHostedService<ReportStudio.Scheduling.MetricSnapshotWorker>();
builder.Services.AddHostedService<ReportStudio.Scheduling.AgentInspectionWorker>();

var extractOptions = new ReportStudio.Data.ExtractStoreOptions
{
    // 0 means unlimited for older configs; default to a sane per-tenant cap (2 GB) instead.
    MaxBytesPerTenant = builder.Configuration.GetValue("Extracts:MaxBytesPerTenant", 2L * 1024 * 1024 * 1024),
    TtlMinutes = Math.Max(0, builder.Configuration.GetValue("Extracts:TtlMinutes", 0))
};
builder.Services.AddSingleton(extractOptions);
builder.Services.AddHostedService<ExtractPrewarmService>();
builder.Services.AddSingleton<ExtractBuildQueue>();
builder.Services.AddHostedService<ExtractBuildWorker>();
// DuckDB execution limits / slow-query diagnostics (process-wide; tests run with the unlimited
// statics). The defaults bound one runaway query so it cannot take the whole process — and every
// other tenant — down; raise them for very large extracts.
ReportStudio.Data.DuckDbRuntime.MemoryLimitMb = builder.Configuration.GetValue("DuckDb:MemoryLimitMb", 1024);
ReportStudio.Data.DuckDbRuntime.QueryTimeoutSeconds = builder.Configuration.GetValue("DuckDb:QueryTimeoutSeconds", 300);
ReportStudio.Data.DuckDbRuntime.SlowQueryThresholdMs = builder.Configuration.GetValue("DuckDb:SlowQueryThresholdMs", 0);
// A memory limit makes DuckDB spill; give it a writable directory under the data root by default
// instead of the process working directory.
var duckDbTemp = builder.Configuration["DuckDb:TempDirectory"];
ReportStudio.Data.DuckDbRuntime.TempDirectory = string.IsNullOrWhiteSpace(duckDbTemp)
    ? Path.Combine(dataRoot, "tmp", "duckdb")
    : duckDbTemp;
// Safety cap for reads that materialise rows in memory (0 = unlimited).
ReportStudio.Data.DatabaseSourceReader.DefaultMaxRowsPerRead =
    builder.Configuration.GetValue("Limits:MaxRowsPerRead", 1_000_000);
var slowQueryLog = builder.Configuration["DuckDb:SlowLogPath"];
ReportStudio.Data.DuckDbRuntime.SlowLogPath = string.IsNullOrWhiteSpace(slowQueryLog)
    ? Path.Combine(dataRoot, "logs", "slow-queries.jsonl")
    : slowQueryLog;

builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<ReportStudio.Security.RowSecurityContext>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<TenantAuthorization>();
builder.Services.AddScoped(sp => sp.GetRequiredService<TenantContext>().Paths);
builder.Services.AddScoped(sp => sp.GetRequiredService<TenantContext>().Store);
builder.Services.AddScoped(sp => sp.GetRequiredService<TenantContext>().Blobs);
builder.Services.AddScoped<IDataFileStore>(sp => new LocalDataFileStore(sp.GetRequiredService<AppPaths>()));
builder.Services.AddScoped<XlsxService>();
builder.Services.AddScoped<ReportStudio.Notifications.NotificationService>();
builder.Services.AddScoped<ReportStudio.Parameters.ParameterOptionsResolver>();
builder.Services.AddScoped<DatabaseSourceReader>();
builder.Services.AddScoped<MetricEngine>();
builder.Services.AddScoped(sp => sp.GetRequiredService<TenantContext>().MetricSnapshots);
builder.Services.AddScoped(sp => sp.GetRequiredService<TenantContext>().Snapshots);
builder.Services.AddScoped<MetricSnapshotService>();
builder.Services.AddScoped<MetricHistoryService>();
builder.Services.AddScoped<TableEngine>();
builder.Services.AddScoped<DocxRenderer>();
builder.Services.AddScoped<TemplateScanner>();
PdfService.Configure(builder.Configuration["Pdf:LibreOfficePath"]);
HtmlPdfConverter.Configure(builder.Configuration["Pdf:ChromiumPath"]);
builder.Services.AddScoped(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    return new PdfService(sp.GetRequiredService<AppPaths>(),
        config["Pdf:LibreOfficePath"],
        config.GetValue("Pdf:TimeoutSeconds", 120));
});
builder.Services.AddScoped<HtmlTemplateRenderer>();
builder.Services.AddScoped<PptxRenderer>();
builder.Services.AddScoped<ReportRunner>();

// ---------------------------------------------------------------- AI assistant (optional)

// The assistant is OpenAI-compatible and off until a model is configured. Registered clients are
// scoped so every tool runs with the caller's TenantContext + RowSecurityContext.
var agentOptions = new AgentOptions();
builder.Configuration.GetSection("Agent").Bind(agentOptions);
builder.Services.AddSingleton(agentOptions);
builder.Services.AddHttpClient("agent", client =>
{
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(agentOptions.TimeoutSeconds, 10, 600));
});
builder.Services.AddScoped<IChatCompletionClient>(sp => new OpenAiCompatibleChatClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("agent"), agentOptions));
// Separate (optional) vision model for reading reference images; empty Vision fields inherit the
// main chat model / base URL / key, so a vision-capable chat model works without extra config.
builder.Services.AddHttpClient("agent-vision", client =>
{
    client.Timeout = TimeSpan.FromSeconds(agentOptions.EffectiveVisionTimeoutSeconds);
});
builder.Services.AddScoped<AgentVisionClient>(sp =>
{
    var effective = new AgentOptions
    {
        Enabled = agentOptions.Enabled,
        BaseUrl = agentOptions.EffectiveVisionBaseUrl,
        ApiKey = agentOptions.EffectiveVisionApiKey,
        Model = agentOptions.EffectiveVisionModel,
        TimeoutSeconds = agentOptions.EffectiveVisionTimeoutSeconds,
        Temperature = 0.1,
        MaxTokens = agentOptions.MaxTokens,
        Headers = agentOptions.Headers,
        SessionHeaderName = ""
    };
    var client = new OpenAiCompatibleChatClient(
        sp.GetRequiredService<IHttpClientFactory>().CreateClient("agent-vision"), effective);
    return new AgentVisionClient(client, effective.Model, agentOptions.IsVisionConfigured);
});
builder.Services.AddScoped<AgentUploadStore>(sp =>
    new AgentUploadStore(sp.GetRequiredService<TenantContext>().Paths.TempDir));
builder.Services.AddScoped<TemplateDoctor>();
builder.Services.AddScoped<ReportReviewService>();
builder.Services.AddScoped<AgentInspectionService>();
builder.Services.AddScoped<AgentToolCatalog>();
builder.Services.AddScoped<IAgentSkillStore>(sp =>
{
    var context = sp.GetRequiredService<TenantContext>();
    var tenant = context.Tenant ?? throw new InvalidOperationException("租户上下文尚未绑定。");
    return sp.GetRequiredService<TenantRegistry>().AgentSkillsFor(tenant.Id);
});
builder.Services.AddScoped<AgentRunner>();
builder.Services.AddScoped<AgentWorkflowRunner>();

// ---------------------------------------------------------------- json / limits

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
    options.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});

// OpenAPI document: served at /api/openapi.json (GET, no tenant required) for API discovery and
// for generating frontend/src/lib/api-types.ts. Disable with OpenApi:Enabled=false if unwanted.
if (builder.Configuration.GetValue("OpenApi:Enabled", true))
{
    builder.Services.AddOpenApi("v1", options =>
    {
        options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info.Title = "ReportStudio API";
            document.Info.Version = "1.0.0";
            document.Info.Description =
                "ReportStudio HTTP API. Tenant endpoints accept the cookie session created by " +
                "/api/auth/login or an API key (Authorization: Bearer <key> / X-Api-Key).";
            return Task.CompletedTask;
        });
    });
}

builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 64L * 1024 * 1024);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 64L * 1024 * 1024);

// ---------------------------------------------------------------- rate limiting

var apiPerMinute = builder.Configuration.GetValue("Limits:RequestsPerMinute", 300);
var jobPerMinute = builder.Configuration.GetValue("Limits:JobsPerMinute", 30);
var agentPerMinute = builder.Configuration.GetValue("Limits:AgentPerMinute", 10);

// Per signed-in account (tenant + user id) inside one tenant; API-key callers share the
// tenant bucket because they have no user id. This lets thousands of users share one tenant
// without pooling into a single 300 req/min bucket.
static string RateLimitActor(HttpContext context)
{
    var tenant = context.Items[TenantAuthMiddleware.TenantItemKey] as string ?? "anonymous";
    var userId = context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    return string.IsNullOrWhiteSpace(userId) ? "t:" + tenant : $"u:{tenant}:{userId}";
}

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
            return RateLimitPartition.GetNoLimiter("static");

        return RateLimitPartition.GetFixedWindowLimiter(RateLimitActor(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = apiPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 20,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
    });
    options.AddPolicy("jobs", context =>
    {
        return RateLimitPartition.GetFixedWindowLimiter("jobs:" + RateLimitActor(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = jobPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
    });
    options.AddPolicy("agent", context =>
    {
        return RateLimitPartition.GetFixedWindowLimiter("agent:" + RateLimitActor(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, agentPerMinute),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
    });
});
builder.Services.AddSingleton<HeavyRequestGate>();

// A failing background service (for example a transient database timeout) must not stop the
// web host. Each worker catches and retries its own errors; this is the last-resort guard.
builder.Services.Configure<HostOptions>(options =>
    options.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);

// Data source preview limits: never load a whole large table into memory just to show a page.
var previewOptions = new PreviewOptions
{
    TimeoutSeconds = Math.Clamp(builder.Configuration.GetValue("Preview:TimeoutSeconds", 20), 1, 600),
    MaxScanRows = Math.Clamp(builder.Configuration.GetValue("Preview:MaxScanRows", 50_000), 1, 5_000_000),
    CommandTimeoutSeconds = Math.Clamp(builder.Configuration.GetValue("Database:CommandTimeoutSeconds", 60), 1, 600),
    AutoBuildExtract = builder.Configuration.GetValue("Preview:AutoBuildExtract", true),
    AutoBuildExtractMinRows = Math.Clamp(
        builder.Configuration.GetValue("Preview:AutoBuildExtractMinRows", 5000), 0, 5_000_000)
};
builder.Services.AddSingleton(previewOptions);

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "rs_auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        // SameAsRequest keeps plain-HTTP local deployments working; set Auth:CookieSecurePolicy=Always
        // behind a TLS-terminating proxy that does not forward the scheme.
        options.Cookie.SecurePolicy =
            builder.Configuration.GetValue("Auth:CookieSecurePolicy", CookieSecurePolicy.SameAsRequest);
        options.Events.OnRedirectToLogin = ctx =>
        {
            ctx.Response.StatusCode = 401;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();

var app = builder.Build();

// Caught exceptions are turned into API messages; the full detail goes to the log.
ApiError.Configure(app.Logger);

// ---------------------------------------------------------------- pipeline

// Unhandled exceptions become a JSON error with a trace id; the detail stays in the log.
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var feature = context.Features.Get<IExceptionHandlerFeature>();
    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ReportStudio.Api");
    if (feature?.Error is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
    {
        // The client went away; there is nobody left to answer.
        context.Response.StatusCode = 499;
        return;
    }

    logger.LogError(feature?.Error, "Unhandled exception for {Method} {Path}", context.Request.Method,
        context.Request.Path);
    using var language = ReportStudio.Localization.Loc.UseLanguage(context.Request.Headers.AcceptLanguage.ToString());
    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    context.Response.ContentType = "application/json; charset=utf-8";
    await context.Response.WriteAsJsonAsync(new
    {
        error = ReportStudio.Localization.Loc.T("服务器内部错误，请稍后重试。"),
        code = "internal_error",
        traceId = Activity.Current?.Id ?? context.TraceIdentifier
    });
}));

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseMiddleware<LocalizationMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<SecurityMiddleware>();
app.UseMiddleware<TenantAuthMiddleware>();
app.UseRateLimiter();
app.UseMiddleware<HeavyRequestLimiter>();

if (builder.Configuration.GetValue("OpenApi:Enabled", true))
    app.MapOpenApi("/api/openapi.json");

app.MapReportApi();
app.MapJobApi();
app.MapAdminApi();
app.MapAuthApi();
app.MapTenantApi();
app.MapDashboardApi();
app.MapScheduleApi();
app.MapTableLayoutApi();
app.MapExtractApi();
app.MapDiagnosticsApi();
app.MapFolderApi();
app.MapAlertApi();
app.MapMetricSnapshotApi();
app.MapGovernanceApi();
app.MapFeatureApi();
app.MapNotificationApi();
app.MapShareApi();
app.MapAgentApi();
app.MapGet("/api/health", (IJobQueue queue, RenderWorker worker) =>
{
    IReadOnlyDictionary<string, long>? counts = null;
    if (postgres is not null)
    {
        try { counts = postgres.Counts(); } catch { /* health stays 200; the counts are diagnostic only */ }
    }

    var depth = queue is IJobQueueStats stats
        ? SafeDepth(stats)
        : (JobQueueDepth?)null;

    return Results.Ok(new
    {
        status = "ok",
        tenants = tenants.Tenants.Count,
        workerId = worker.WorkerId,
        storage = storageProvider,
        storageCounts = counts,
        queue = depth is null ? null : new
        {
            queued = depth.Value.Queued,
            running = depth.Value.Running,
            oldestQueuedSeconds = depth.Value.OldestQueuedSeconds
        },
        pdf = PdfService.Available,
        word = PdfService.WordAvailable,
        libreOffice = PdfService.LibreOfficeAvailable,
        chromium = HtmlPdfConverter.Available,
        time = DateTime.Now
    });
});

// SPA fallback for Vue Router (history mode)
app.MapFallbackToFile("index.html");

if (exportOpenApiPath is not null)
{
    // The document provider is internal, so export through the mapped endpoint on an ephemeral
    // loopback port.
    app.Urls.Add("http://127.0.0.1:0");
    await app.StartAsync();
    var addresses = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
        .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!
        .Addresses;
    using var client = new HttpClient { BaseAddress = new Uri(addresses.First()) };
    var json = await client.GetStringAsync("/api/openapi.json");
    // Drop the ephemeral loopback server URL so the committed document is deterministic.
    var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
    node.Remove("servers");
    var fullPath = Path.GetFullPath(exportOpenApiPath);
    Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
    var documentJson = node.ToJsonString(new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    }).Replace("\r\n", "\n");
    File.WriteAllText(fullPath, documentJson + "\n", new System.Text.UTF8Encoding(false));
    Console.WriteLine($"OpenAPI document written to {fullPath}");
    await app.StopAsync();
    return;
}

app.Run();

static JobQueueDepth? SafeDepth(IJobQueueStats stats)
{
    try { return stats.Depth(); }
    catch { return null; } // the health endpoint stays 200; queue depth is diagnostic only
}

/// <summary>Exposed for integration tests.</summary>
public partial class Program;
