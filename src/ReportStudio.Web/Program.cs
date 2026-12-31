using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using ReportStudio;
using ReportStudio.Agent;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Rendering;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Storage.Persistence.Postgres;
using ReportStudio.Tables;
using ReportStudio.Tenancy;

var builder = WebApplication.CreateBuilder(args);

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

// One queue per process: an in-memory channel for a single instance, or claims on the
// render_job table so several instances share the work (FOR UPDATE SKIP LOCKED).
var queuePoll = TimeSpan.FromMilliseconds(Math.Clamp(builder.Configuration.GetValue("Storage:QueuePollMs", 500), 50, 60_000));
builder.Services.AddSingleton<IJobQueue>(_ => postgres is null
    ? new ChannelJobQueue()
    : new PostgresJobQueue(postgres, queuePoll));
builder.Services.AddSingleton(sp => new LeaderElection(postgres, sp.GetRequiredService<ILogger<LeaderElection>>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<LeaderElection>());
builder.Services.AddSingleton<RenderWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RenderWorker>());
builder.Services.AddHostedService<CleanupService>();
builder.Services.AddHostedService<QueueMonitorService>();
builder.Services.AddHostedService<ReportStudio.Scheduling.ScheduleWorker>();
builder.Services.AddHostedService<ReportStudio.Scheduling.AlertWorker>();
builder.Services.AddHostedService<ReportStudio.Scheduling.MetricSnapshotWorker>();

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
// DuckDB execution limits / slow-query diagnostics (process-wide; tests do not run this host).
ReportStudio.Data.DuckDbRuntime.MemoryLimitMb = builder.Configuration.GetValue("DuckDb:MemoryLimitMb", 512);
ReportStudio.Data.DuckDbRuntime.QueryTimeoutSeconds = builder.Configuration.GetValue("DuckDb:QueryTimeoutSeconds", 60);
ReportStudio.Data.DuckDbRuntime.SlowQueryThresholdMs = builder.Configuration.GetValue("DuckDb:SlowQueryThresholdMs", 0);
ReportStudio.Data.DuckDbRuntime.TempDirectory = builder.Configuration["DuckDb:TempDirectory"];
var slowQueryLog = builder.Configuration["DuckDb:SlowLogPath"];
ReportStudio.Data.DuckDbRuntime.SlowLogPath = string.IsNullOrWhiteSpace(slowQueryLog)
    ? Path.Combine(dataRoot, "logs", "slow-queries.jsonl")
    : slowQueryLog;

builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<ReportStudio.Security.RowSecurityContext>();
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
builder.Services.AddScoped<AgentToolCatalog>();
builder.Services.AddScoped<IAgentSkillStore>(sp =>
{
    var context = sp.GetRequiredService<TenantContext>();
    var tenant = context.Tenant ?? throw new InvalidOperationException("租户上下文尚未绑定。");
    return sp.GetRequiredService<TenantRegistry>().AgentSkillsFor(tenant.Id);
});
builder.Services.AddScoped<AgentRunner>();

// ---------------------------------------------------------------- json / limits

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
    options.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});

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
        options.Events.OnRedirectToLogin = ctx =>
        {
            ctx.Response.StatusCode = 401;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();

var app = builder.Build();

// ---------------------------------------------------------------- pipeline

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseMiddleware<LocalizationMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<TenantAuthMiddleware>();
app.UseRateLimiter();
app.UseMiddleware<HeavyRequestLimiter>();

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

app.Run();

static JobQueueDepth? SafeDepth(IJobQueueStats stats)
{
    try { return stats.Depth(); }
    catch { return null; } // the health endpoint stays 200; queue depth is diagnostic only
}

/// <summary>Exposed for integration tests.</summary>
public partial class Program;
