using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using ReportStudio;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Rendering;
using ReportStudio.Tables;
using ReportStudio.Tenancy;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------- storage

var dataSetting = builder.Configuration["DataDir"] ?? "../../data";
var dataRoot = Path.IsPathRooted(dataSetting)
    ? dataSetting
    : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, dataSetting));

// Tenants own their data; the registry migrates an existing single-tenant data/ folder on first run.
var tenants = new TenantRegistry(dataRoot);
var platformUsers = new PlatformUserStore(tenants.SystemDir);
// Upgrade path: users created before memberships existed join their DefaultTenantId.
tenants.EnsureMemberships(platformUsers.Users);
builder.Services.AddSingleton(tenants);
builder.Services.AddSingleton(platformUsers);
builder.Services.AddSingleton(new FileLinkService(tenants.SystemDir, builder.Configuration["Signing:Secret"]));
builder.Services.AddSingleton<RenderQueue>();
builder.Services.AddSingleton<RenderWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RenderWorker>());
builder.Services.AddHostedService<CleanupService>();

builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped(sp => sp.GetRequiredService<TenantContext>().Paths);
builder.Services.AddScoped(sp => sp.GetRequiredService<TenantContext>().Store);
builder.Services.AddScoped<XlsxService>();
builder.Services.AddScoped<DatabaseSourceReader>();
builder.Services.AddScoped<MetricEngine>();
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

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
            return RateLimitPartition.GetNoLimiter("static");

        var tenant = context.Items[TenantAuthMiddleware.TenantItemKey] as string ?? "anonymous";
        return RateLimitPartition.GetFixedWindowLimiter(tenant, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = apiPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 20,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
    });
    options.AddPolicy("jobs", context =>
    {
        var tenant = context.Items[TenantAuthMiddleware.TenantItemKey] as string ?? "anonymous";
        return RateLimitPartition.GetFixedWindowLimiter("jobs:" + tenant, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = jobPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
    });
});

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

app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<TenantAuthMiddleware>();
app.UseRateLimiter();

app.MapReportApi();
app.MapJobApi();
app.MapAdminApi();
app.MapAuthApi();
app.MapTenantApi();
app.MapDashboardApi();
app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok",
    tenants = tenants.Tenants.Count,
    pdf = PdfService.Available,
    word = PdfService.WordAvailable,
    libreOffice = PdfService.LibreOfficeAvailable,
    chromium = HtmlPdfConverter.Available,
    time = DateTime.Now
}));

// SPA fallback for Vue Router (history mode)
app.MapFallbackToFile("index.html");

app.Run();

/// <summary>Exposed for integration tests.</summary>
public partial class Program;
