using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ReportStudio.Models;

namespace ReportStudio.Cli;

public sealed class ContentDeployOptions
{
    public string? BaseUrl { get; set; }
    public string? ApiKey { get; set; }
    public bool DryRun { get; set; }
    /// <summary>Require the <c>cli.content-as-code</c> feature flag to be enabled on the server.</summary>
    public bool CheckFeatureFlag { get; set; } = true;
}

public sealed class ContentDeployResult
{
    public string Kind { get; init; } = "";
    public string Id { get; init; } = "";
    public string Action { get; init; } = "";
    public bool Ok { get; init; }
    public string? Error { get; init; }
}

public sealed class ContentDeployReport
{
    public bool DryRun { get; init; }
    public List<ContentDeployResult> Results { get; } = new();
    public bool Ok => Results.All(item => item.Ok);
    public int Created => Results.Count(item => item.Action == "create");
    public int Updated => Results.Count(item => item.Action == "update");
    public int Failed => Results.Count(item => !item.Ok);
}

/// <summary>
/// Deploys a validated bundle to a ReportStudio server through the public HTTP API, in dependency
/// order (parameters → connections → datasources → metrics → tables → table layouts → dashboards →
/// schedules → alerts). Existing definitions get their current version attached so optimistic
/// concurrency works; create/update decisions are based on the server's list endpoints.
/// </summary>
public sealed class ContentDeployer
{
    public const string FeatureKey = "cli.content-as-code";
    private readonly HttpClient _http;

    public ContentDeployer(HttpClient http) => _http = http;

    public async Task<ContentDeployReport> DeployAsync(ContentBundle bundle, ContentDeployOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(options.BaseUrl) && _http.BaseAddress is null)
            _http.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey.Trim());

        if (options.CheckFeatureFlag)
        {
            var flags = await GetJsonAsync("/api/features", cancellationToken);
            var enabled = flags.ValueKind == JsonValueKind.Object &&
                          flags.TryGetProperty("flags", out var map) &&
                          map.TryGetProperty(FeatureKey, out var flag) &&
                          flag.ValueKind == JsonValueKind.True;
            if (!enabled)
                throw new InvalidOperationException(
                    $"功能开关 {FeatureKey} 未开启；请平台管理员先调用 PUT /api/admin/features/{FeatureKey} 开启后再部署。");
        }

        var report = new ContentDeployReport { DryRun = options.DryRun };
        await UpsertAsync(report, "parameter", "/api/parameters", bundle.Parameters, options, cancellationToken);
        await UpsertAsync(report, "connection", "/api/connections", bundle.Connections, options, cancellationToken);
        await UpsertAsync(report, "datasource", "/api/datasources", bundle.Datasources, options, cancellationToken);
        await UpsertAsync(report, "metric", "/api/metrics", bundle.Metrics, options, cancellationToken);
        await UpsertAsync(report, "table", "/api/tables", bundle.Tables, options, cancellationToken);
        await UpsertAsync(report, "tableLayout", "/api/table-layouts", bundle.TableLayouts, options, cancellationToken);
        await UpsertAsync(report, "dashboard", "/api/dashboards", bundle.Dashboards, options, cancellationToken);
        await UpsertAsync(report, "schedule", "/api/schedules", bundle.Schedules, options, cancellationToken);
        await UpsertAsync(report, "alert", "/api/alerts", bundle.Alerts, options, cancellationToken);
        return report;
    }

    private async Task UpsertAsync<T>(ContentDeployReport report, string kind, string endpoint, IReadOnlyList<T> items,
        ContentDeployOptions options, CancellationToken cancellationToken) where T : class, IDefinition
    {
        if (items is null || items.Count == 0) return;
        var existing = await LoadVersionsAsync(endpoint, cancellationToken);
        foreach (var item in items)
        {
            var id = item.Id ?? "";
            var exists = existing.TryGetValue(id, out var version);
            var action = exists ? "update" : "create";
            if (options.DryRun)
            {
                report.Results.Add(new ContentDeployResult { Kind = kind, Id = id, Action = action, Ok = true });
                continue;
            }

            item.Version = exists ? version : 0;
            var json = JsonSerializer.Serialize(item, ContentBundle.JsonOptions);
            try
            {
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await _http.PostAsync(endpoint, content, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    report.Results.Add(new ContentDeployResult { Kind = kind, Id = id, Action = action, Ok = true });
                }
                else
                {
                    report.Results.Add(new ContentDeployResult
                    {
                        Kind = kind, Id = id, Action = action, Ok = false,
                        Error = ErrorMessage(response, body)
                    });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Results.Add(new ContentDeployResult
                {
                    Kind = kind, Id = id, Action = action, Ok = false, Error = ex.Message
                });
            }
        }
    }

    private async Task<Dictionary<string, int>> LoadVersionsAsync(string endpoint, CancellationToken cancellationToken)
    {
        var root = await GetJsonAsync(endpoint, cancellationToken);
        var versions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (root.ValueKind != JsonValueKind.Array) return versions;
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = item.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.String
                ? idValue.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(id)) continue;
            var version = 0;
            if (item.TryGetProperty("version", out var versionValue) && versionValue.ValueKind == JsonValueKind.Number)
                versionValue.TryGetInt32(out version);
            versions[id!] = version;
        }
        return versions;
    }

    private async Task<JsonElement> GetJsonAsync(string endpoint, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(endpoint, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GET {endpoint} 失败：{ErrorMessage(response, body)}");
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "null" : body);
        return document.RootElement.Clone();
    }

    private static string ErrorMessage(HttpResponseMessage response, string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.String)
                return error.GetString() ?? $"HTTP {(int)response.StatusCode}";
        }
        catch (JsonException)
        {
            // Fall through to the raw status text.
        }
        return string.IsNullOrWhiteSpace(body) ? $"HTTP {(int)response.StatusCode}" : body.Trim();
    }
}
