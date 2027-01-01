using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using ReportStudio.Cli;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Tests over the real HTTP pipeline: cookie authentication, tenant binding, the security
/// middleware and the endpoints. Every test gets its own data directory and the JSON storage
/// backend, so nothing touches the repository's data folder.
/// </summary>
public sealed class HttpApiTests : IDisposable
{
    private const string ConnectionString = "Server=db.internal;Port=3306;Database=reports;Uid=ro;Pwd=s3cret;";

    private const string DbSourceJson = """
        {"id":"ds_db","name":"外部库","type":"mysql","connectionString":"Server=db.internal;Port=3306;Database=reports;Uid=ro;Pwd=s3cret;","table":"orders","rowSecurity":[{"name":"只看浦东","clause":"\"公司\" = '浦东'","roles":["Member"]}]}
        """;

    private const string CloneSourceJson = """
        {"id":"ds_clone","name":"克隆","type":"mysql","connectionString":"Server=db.internal;Port=3306;Database=reports;Uid=ro;Pwd=s3cret;","table":"orders"}
        """;

    private const string AdHocDefinitionJson = """
        {"id":"ds_other","name":"临时","type":"mysql","connectionString":"Server=db.internal;Port=3306;Database=reports;Uid=ro;Pwd=s3cret;","table":"orders"}
        """;

    private readonly string _root;
    private readonly WebApplicationFactory<Program> _factory;

    public HttpApiTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "http", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        SetHostSettings(new Dictionary<string, string?>());
        _factory = new WebApplicationFactory<Program>();
    }

    /// <summary>
    /// Overrides the host settings through environment variables: for a minimal host they are the one
    /// configuration source applied after appsettings.json, while WebApplicationFactory's
    /// ConfigureAppConfiguration runs before it and would be overwritten by the repository's
    /// appsettings.json (Storage:Provider=postgres).
    /// </summary>
    private void SetHostSettings(Dictionary<string, string?> overrides)
    {
        var settings = new Dictionary<string, string?>
        {
            ["DataDir"] = Path.Combine(_root, "data"),
            ["Storage__Provider"] = "json",
            ["Schedules__WorkerEnabled"] = "false",
            ["Alerts__WorkerEnabled"] = "false",
            ["Agent__Inspection__WorkerEnabled"] = "false",
            ["Extracts__PrewarmIntervalMinutes"] = "0",
            ["Agent__Enabled"] = "false",
            ["Tenancy__SelfSignupCreatesTenant"] = "true",
            ["Tenancy__SeedNewTenants"] = "false",
            ["Tenancy__MembersCanManageDatasources"] = null,
        };
        foreach (var pair in overrides) settings[pair.Key] = pair.Value;
        foreach (var pair in settings) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
    }

    // ---------------------------------------------------------------- helpers

    private static HttpContent Json(string body) => new StringContent(body, Encoding.UTF8, "application/json");

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJsonAsync(response);
    }

    private static JsonElement FindSource(JsonElement sources, string id) =>
        sources.EnumerateArray().Single(item => item.GetProperty("id").GetString() == id);

    private static async Task<HttpClient> RegisterAsync(WebApplicationFactory<Program> factory, string email)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsync("/api/auth/register",
            Json($"{{\"email\":\"{email}\",\"password\":\"Passw0rd!\"}}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    /// <summary>Owner (platform administrator of the default tenant) plus a Member of the same tenant.</summary>
    private static async Task<(HttpClient Owner, HttpClient Member)> SetupAsync(WebApplicationFactory<Program> factory)
    {
        var owner = await RegisterAsync(factory, "owner@example.com");
        var member = await RegisterAsync(factory, "member@example.com");

        var tenantId = (await GetJsonAsync(owner, "/api/auth/me")).GetProperty("defaultTenantId").GetString();
        Assert.False(string.IsNullOrEmpty(tenantId));

        var invite = await owner.PostAsync("/api/tenant/members",
            Json("{\"email\":\"member@example.com\",\"role\":\"Member\"}"));
        Assert.Equal(HttpStatusCode.OK, invite.StatusCode);

        var switched = await member.PostAsync("/api/auth/switch-tenant", Json($"{{\"tenantId\":\"{tenantId}\"}}"));
        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);

        return (owner, member);
    }

    // ---------------------------------------------------------------- tests

    [Fact]
    public async Task Unauthenticated_api_calls_are_rejected()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/datasources");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Health_is_public_and_carries_security_headers()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("SAMEORIGIN", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.True(response.Headers.Contains("Content-Security-Policy-Report-Only"));
    }

    [Fact]
    public async Task OpenApi_document_is_public_and_lists_endpoints_and_schemas()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/openapi.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await ReadJsonAsync(response);
        Assert.StartsWith("3.", document.GetProperty("openapi").GetString());
        Assert.Equal("ReportStudio API", document.GetProperty("info").GetProperty("title").GetString());
        var paths = document.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/datasources", out _));
        Assert.True(paths.TryGetProperty("/api/tenant/members/{userId}/grants", out _));
        Assert.True(paths.TryGetProperty("/api/definitions/{kind}/{id}/rollback", out _));
        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("DataSourceDefinition", out _));
        Assert.True(schemas.TryGetProperty("MemberGrantsRequest", out _));
        Assert.True(schemas.TryGetProperty("RollbackRequest", out _));
    }

    [Fact]
    public async Task Content_as_code_cli_deploy_creates_and_updates_definitions()
    {
        var owner = await RegisterAsync(_factory, "cli-owner@example.com");
        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsync("/api/admin/features/cli.content-as-code", Json("{\"enabled\":true}"))).StatusCode);
        var dir = Path.Combine(_root, "cli-pack");
        Directory.CreateDirectory(dir);
        var bundleFile = Path.Combine(dir, "content.json");
        async Task WriteBundle(string metricName) => await File.WriteAllTextAsync(bundleFile, $$"""
            {
              "parameters": [{ "id": "p_cli", "name": "period", "type": "text", "project": "CLI 项目" }],
              "datasources": [{ "id": "ds_cli", "name": "CLI 库", "type": "mysql", "connectionString": "Server=db;Uid=ro;Pwd=x;", "table": "orders", "project": "CLI 项目" }],
              "metrics": [{ "id": "m_cli", "name": "{{metricName}}", "sourceId": "ds_cli", "agg": "sum", "field": "amount", "project": "CLI 项目" }],
              "dashboards": [{ "id": "d_cli", "name": "CLI 报告", "project": "CLI 项目", "canvases": [{ "id": "c1", "name": "画布", "cards": [{ "id": "k1", "type": "chart", "chartType": "bar", "metricId": "m_cli", "x": 0, "y": 0, "w": 300, "h": 180 }] }] }]
            }
            """);

        await WriteBundle("CLI 度量");
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await CliApp.RunAsync(new[] { "deploy", dir }, output, error, _ => owner);
        Assert.True(exit == 0, output + " | " + error);
        Assert.Contains("[create] metric/m_cli", output.ToString());
        Assert.Contains("[create] datasource/ds_cli", output.ToString());

        var metric = (await GetJsonAsync(owner, "/api/metrics")).EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "m_cli");
        Assert.Equal("CLI 度量", metric.GetProperty("name").GetString());
        Assert.Equal(1, metric.GetProperty("version").GetInt32());
        var source = (await GetJsonAsync(owner, "/api/datasources")).EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "ds_cli");
        Assert.Equal("CLI 库", source.GetProperty("name").GetString());
        Assert.Contains((await GetJsonAsync(owner, "/api/parameters")).EnumerateArray(),
            item => item.GetProperty("id").GetString() == "p_cli");
        Assert.Equal("CLI 报告", (await GetJsonAsync(owner, "/api/dashboards/d_cli")).GetProperty("name").GetString());

        // Deploying again updates the existing metric (optimistic concurrency: version 1 → 2).
        await WriteBundle("CLI 度量 v2");
        output = new StringWriter();
        exit = await CliApp.RunAsync(new[] { "deploy", dir }, output, error, _ => owner);
        Assert.True(exit == 0, output + " | " + error);
        Assert.Contains("[update] metric/m_cli", output.ToString());
        metric = (await GetJsonAsync(owner, "/api/metrics")).EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "m_cli");
        Assert.Equal("CLI 度量 v2", metric.GetProperty("name").GetString());
        Assert.Equal(2, metric.GetProperty("version").GetInt32());

        // Dry run reports the plan without writing anything.
        await WriteBundle("CLI 度量 v3");
        output = new StringWriter();
        exit = await CliApp.RunAsync(new[] { "deploy", dir, "--dry-run" }, output, error, _ => owner);
        Assert.Equal(0, exit);
        Assert.Contains("dry-run", output.ToString());
        metric = (await GetJsonAsync(owner, "/api/metrics")).EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "m_cli");
        Assert.Equal("CLI 度量 v2", metric.GetProperty("name").GetString());

        // Deployment is blocked while the cli.content-as-code flag is off.
        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsync("/api/admin/features/cli.content-as-code", Json("{\"enabled\":false}"))).StatusCode);
        output = new StringWriter();
        error = new StringWriter();
        exit = await CliApp.RunAsync(new[] { "deploy", dir }, output, error, _ => owner);
        Assert.Equal(1, exit);
        Assert.Contains("cli.content-as-code", error.ToString());
    }

    [Fact]
    public async Task Enterprise_connectors_are_gated_by_the_feature_flag()
    {
        var (owner, member) = await SetupAsync(_factory);
        var providersBefore = (await GetJsonAsync(member, "/api/datasources/providers")).EnumerateArray().ToList();
        Assert.DoesNotContain(providersBefore, item => item.GetProperty("id").GetString() == "sqlserver");
        Assert.Equal(6, providersBefore.Count);

        static string SqlServerSource(string id) => JsonSerializer.Serialize(new
        {
            id,
            name = id,
            type = "sqlserver",
            connectionString = "Server=db.internal,1433;Database=reports;User Id=sa;Password=x;TrustServerCertificate=True;",
            table = "orders",
            project = "默认项目"
        });
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PostAsync("/api/datasources", Json(SqlServerSource("ds_mssql")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PostAsync("/api/connections", Json("{\"id\":\"conn_mssql\",\"name\":\"SQL Server\",\"type\":\"sqlserver\",\"connectionString\":\"Server=db;Database=x;\"}"))).StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsync("/api/admin/features/connectors.enterprise", Json("{\"enabled\":true}"))).StatusCode);
        var providersAfter = (await GetJsonAsync(member, "/api/datasources/providers")).EnumerateArray().ToList();
        Assert.Equal(14, providersAfter.Count);
        var sqlServer = providersAfter.Single(item => item.GetProperty("id").GetString() == "sqlserver");
        Assert.True(sqlServer.GetProperty("capabilities").GetProperty("enterprise").GetBoolean());
        Assert.True(sqlServer.GetProperty("enabled").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(sqlServer.GetProperty("capabilities").GetProperty("driverHint").GetString()));
        Assert.Contains(providersAfter, item => item.GetProperty("id").GetString() == "kingbase" &&
                                                item.GetProperty("capabilities").GetProperty("externalDriver").GetBoolean() == false);
        Assert.Contains(providersAfter, item => item.GetProperty("id").GetString() == "oracle" &&
                                                item.GetProperty("capabilities").GetProperty("externalDriver").GetBoolean());

        await CreateAsync(owner, "/api/datasources", SqlServerSource("ds_mssql"));
        await CreateAsync(owner, "/api/connections",
            "{\"id\":\"conn_mssql\",\"name\":\"SQL Server\",\"type\":\"sqlserver\",\"connectionString\":\"Server=db;Database=x;\"}");
    }

    [Fact]
    public async Task Share_tokens_expose_a_dashboard_anonymously_until_revoked_or_disabled()
    {
        var (owner, member) = await SetupAsync(_factory);
        await CreateAsync(owner, "/api/dashboards", """
            {"id":"d_share","name":"分享报告","canvases":[{"id":"c1","name":"画布","cards":[{"id":"k1","type":"text","text":"hello"}]}]}
            """);

        var denied = await owner.PostAsync("/api/share-tokens",
            Json("{\"name\":\"嵌入\",\"resourceId\":\"d_share\"}"));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsync("/api/admin/features/embed.share", Json("{\"enabled\":true}"))).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PostAsync("/api/share-tokens",
                Json($"{{\"name\":\"过期\",\"resourceId\":\"d_share\",\"expiresAt\":\"{DateTime.Now.AddHours(-1):O}\"}}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.PostAsync("/api/share-tokens", Json("{\"name\":\"不存在\",\"resourceId\":\"d_missing\"}"))).StatusCode);

        var created = await owner.PostAsync("/api/share-tokens",
            Json("{\"name\":\"嵌入\",\"resourceId\":\"d_share\"}"));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var raw = createdJson.GetProperty("token").GetString();
        Assert.StartsWith("rst_", raw);
        var tokenId = createdJson.GetProperty("shareToken").GetProperty("id").GetString();
        Assert.Equal("/api/share/" + raw, createdJson.GetProperty("url").GetString());

        // Lists only show metadata, never the raw token or its hash.
        var listText = await (await owner.GetAsync("/api/share-tokens")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(raw!, listText);
        Assert.DoesNotContain(ReportStudio.Tenancy.ShareTokenKeys.Hash(raw!), listText);
        var list = (await GetJsonAsync(member, "/api/share-tokens")).EnumerateArray().ToList();
        var listed = Assert.Single(list);
        Assert.Equal("嵌入", listed.GetProperty("name").GetString());
        Assert.Equal("d_share", listed.GetProperty("resourceId").GetString());
        Assert.True(listed.GetProperty("active").GetBoolean());

        // Anonymous access works without a cookie / API key.
        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/share/rst_invalid")).StatusCode);
        var shared = await GetJsonAsync(anonymous, $"/api/share/{raw}");
        Assert.Equal("分享报告", shared.GetProperty("dashboard").GetProperty("name").GetString());
        Assert.Equal("嵌入", shared.GetProperty("name").GetString());
        var data = await anonymous.PostAsync($"/api/share/{raw}/data", Json("{\"canvasId\":\"c1\"}"));
        Assert.Equal(HttpStatusCode.OK, data.StatusCode);
        var dataJson = await ReadJsonAsync(data);
        Assert.Equal("c1", dataJson.GetProperty("canvasId").GetString());
        Assert.True(dataJson.GetProperty("cards").TryGetProperty("k1", out _));

        var audit = await GetJsonAsync(owner, "/api/audit?limit=50");
        Assert.Contains(audit.EnumerateArray(), entry => entry.GetProperty("action").GetString() == "share.token.create");

        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.DeleteAsync($"/api/share-tokens/{tokenId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/api/share/{raw}")).StatusCode);
        Assert.Contains((await GetJsonAsync(owner, "/api/audit?limit=50")).EnumerateArray(),
            entry => entry.GetProperty("action").GetString() == "share.token.revoke");

        // Creating a second token and switching the feature flag off closes public access too.
        var second = await owner.PostAsync("/api/share-tokens", Json("{\"name\":\"嵌入2\",\"resourceId\":\"d_share\"}"));
        var secondRaw = (await ReadJsonAsync(second)).GetProperty("token").GetString();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"/api/share/{secondRaw}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsync("/api/admin/features/embed.share", Json("{\"enabled\":false}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/api/share/{secondRaw}")).StatusCode);
    }

    [Fact]
    public async Task Notification_subscriptions_crud_and_schedule_reference_validation()
    {
        var (owner, member) = await SetupAsync(_factory);
        var channels = await GetJsonAsync(member, "/api/notifications/channels");
        Assert.Equal(5, channels.GetArrayLength());
        Assert.Contains(channels.EnumerateArray(), item => item.GetProperty("id").GetString() == "dingtalk");
        Assert.Contains(channels.EnumerateArray(), item => item.GetProperty("id").GetString() == "feishu");
        Assert.Contains(channels.EnumerateArray(), item => item.GetProperty("id").GetString() == "webhook");

        var dingTalk = JsonSerializer.Serialize(new
        {
            name = "运营群",
            channel = "dingtalk",
            webhookUrl = "https://oapi.dingtalk.com/robot/send?access_token=tok",
            secret = "SEC1",
            events = new[] { "report", "alert" }
        });
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/notifications/subscriptions", Json(dingTalk))).StatusCode);
        // Webhook channels are gated behind the notify.webhooks feature flag.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await owner.PostAsync("/api/notifications/subscriptions", Json(dingTalk))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsync("/api/admin/features/notify.webhooks", Json("{\"enabled\":true}"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PostAsync("/api/notifications/subscriptions", Json(dingTalk.Replace("oapi.dingtalk.com", "evil.example.com")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PostAsync("/api/notifications/subscriptions",
                Json("{\"name\":\"bad\",\"channel\":\"carrier-pigeon\",\"webhookUrl\":\"https://example.com\"}"))).StatusCode);

        var created = await owner.PostAsync("/api/notifications/subscriptions", Json(dingTalk));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var id = createdJson.GetProperty("id").GetString();
        Assert.False(string.IsNullOrWhiteSpace(id));
        Assert.StartsWith("ntf_", id);
        Assert.Equal("SEC1", createdJson.GetProperty("secret").GetString());
        Assert.Equal("https://oapi.dingtalk.com/robot/send?access_token=tok", createdJson.GetProperty("webhookUrl").GetString());

        // Members see names so they can attach subscriptions, but no secrets or URLs.
        var memberView = Assert.Single((await GetJsonAsync(member, "/api/notifications/subscriptions")).EnumerateArray());
        Assert.Equal("运营群", memberView.GetProperty("name").GetString());
        Assert.Equal("dingtalk", memberView.GetProperty("channel").GetString());
        Assert.Equal(JsonValueKind.Null, memberView.GetProperty("secret").ValueKind);
        Assert.True(memberView.GetProperty("hasSecret").GetBoolean());
        Assert.Equal(JsonValueKind.Null, memberView.GetProperty("webhookUrl").ValueKind);
        Assert.True(memberView.GetProperty("hasWebhookUrl").GetBoolean());
        var ownerView = Assert.Single((await GetJsonAsync(owner, "/api/notifications/subscriptions")).EnumerateArray());
        Assert.Equal("SEC1", ownerView.GetProperty("secret").GetString());

        // Alerts / schedules referencing subscriptions are validated against the tenant's list.
        await CreateAsync(owner, "/api/datasources", SourceBody("ds_n", "默认项目"));
        await CreateAsync(owner, "/api/metrics", MetricBody("m_n", "ds_n", "默认项目"));
        static string AlertBody(string? subscriptionId) => JsonSerializer.Serialize(new
        {
            name = "告警订阅",
            metricId = "m_n",
            @operator = ">",
            threshold = 1,
            frequency = "daily",
            time = "08:00",
            project = "默认项目",
            subscriptionIds = subscriptionId is null ? Array.Empty<string>() : new[] { subscriptionId }
        });
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PostAsync("/api/alerts", Json(AlertBody("missing")))).StatusCode);
        var savedAlert = await owner.PostAsync("/api/alerts", Json(AlertBody(id)));
        Assert.Equal(HttpStatusCode.OK, savedAlert.StatusCode);
        Assert.Equal(new[] { id },
            (await ReadJsonAsync(savedAlert)).GetProperty("subscriptionIds").EnumerateArray()
                .Select(item => item.GetString()).ToArray());

        var audit = await GetJsonAsync(owner, "/api/audit?limit=50");
        Assert.Contains(audit.EnumerateArray(),
            entry => entry.GetProperty("action").GetString() == "notification.subscription.save");

        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.DeleteAsync($"/api/notifications/subscriptions/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.DeleteAsync($"/api/notifications/subscriptions/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.DeleteAsync($"/api/notifications/subscriptions/{id}")).StatusCode);
        Assert.Contains((await GetJsonAsync(owner, "/api/audit?limit=50")).EnumerateArray(),
            entry => entry.GetProperty("action").GetString() == "notification.subscription.delete");
    }

    [Fact]
    public async Task Chart_registry_and_legacy_chart_aliases_are_normalized_on_save()
    {
        var (owner, member) = await SetupAsync(_factory);
        var registry = await GetJsonAsync(member, "/api/charts");
        Assert.Equal(13, registry.GetProperty("charts").GetArrayLength());
        Assert.Equal("1", registry.GetProperty("configVersion").GetString());
        var state = await GetJsonAsync(member, "/api/state");
        Assert.Equal(13, state.GetProperty("charts").GetArrayLength());

        var body = """
            {
              "id": "d_chart_compat",
              "name": "兼容图表",
              "canvases": [
                {
                  "id": "c1",
                  "name": "画布",
                  "cards": [
                    { "id": "k1", "type": "chart", "chartType": "column", "metricId": "m1" },
                    { "id": "k2", "type": "chart", "chartType": "doughnut", "metricId": "m1", "legendPosition": "TOP" },
                    { "id": "k3", "type": "chart", "chartType": "unknown-type", "metricId": "m1" }
                  ]
                }
              ]
            }
            """;
        await CreateAsync(owner, "/api/dashboards", body);
        var saved = await GetJsonAsync(owner, "/api/dashboards/d_chart_compat");
        var cards = saved.GetProperty("canvases")[0].GetProperty("cards").EnumerateArray().ToList();
        Assert.Equal("bar", cards.Single(card => card.GetProperty("id").GetString() == "k1").GetProperty("chartType").GetString());
        var k2 = cards.Single(card => card.GetProperty("id").GetString() == "k2");
        Assert.Equal("donut", k2.GetProperty("chartType").GetString());
        Assert.Equal("top", k2.GetProperty("legendPosition").GetString());
        Assert.Equal("bar", cards.Single(card => card.GetProperty("id").GetString() == "k3").GetProperty("chartType").GetString());
    }

    [Fact]
    public async Task Feature_flags_are_exposed_to_members_and_toggled_through_admin_api()
    {
        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/features")).StatusCode);

        var (owner, member) = await SetupAsync(_factory);
        var features = await GetJsonAsync(member, "/api/features");
        Assert.True(features.GetProperty("flags").GetProperty("ui.datasource-batch-match").GetBoolean());
        Assert.False(features.GetProperty("flags").GetProperty("notify.webhooks").GetBoolean());
        var definitions = features.GetProperty("definitions");
        Assert.Equal(7, definitions.GetArrayLength());
        var webhooks = definitions.EnumerateArray().Single(item => item.GetProperty("key").GetString() == "notify.webhooks");
        Assert.False(string.IsNullOrWhiteSpace(webhooks.GetProperty("owner").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(webhooks.GetProperty("cleanup").GetString()));
        Assert.True(webhooks.TryGetProperty("createdAt", out _));
        Assert.True(webhooks.TryGetProperty("expiresAt", out _));

        // Members cannot toggle flags; the platform admin can.
        var denied = await member.PutAsync("/api/admin/features/notify.webhooks", Json("{\"enabled\":true}"));
        Assert.True(denied.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound);
        var toggled = await owner.PutAsync("/api/admin/features/notify.webhooks", Json("{\"enabled\":true}"));
        Assert.Equal(HttpStatusCode.OK, toggled.StatusCode);
        var toggledBody = await ReadJsonAsync(toggled);
        Assert.True(toggledBody.GetProperty("enabled").GetBoolean());
        Assert.True((await GetJsonAsync(member, "/api/features")).GetProperty("flags")
            .GetProperty("notify.webhooks").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.PutAsync("/api/admin/features/does.not.exist", Json("{\"enabled\":true}"))).StatusCode);
    }

    [Fact]
    public async Task Owner_sees_connection_strings_and_member_does_not()
    {
        var (owner, member) = await SetupAsync(_factory);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync("/api/datasources", Json(DbSourceJson))).StatusCode);

        var ownerView = FindSource(await GetJsonAsync(owner, "/api/datasources"), "ds_db");
        Assert.Equal(ConnectionString, ownerView.GetProperty("connectionString").GetString());

        var memberView = FindSource(await GetJsonAsync(member, "/api/datasources"), "ds_db");
        Assert.Equal(JsonValueKind.Null, memberView.GetProperty("connectionString").ValueKind);

        var state = await GetJsonAsync(member, "/api/state");
        Assert.Equal(JsonValueKind.Null,
            FindSource(state.GetProperty("datasources"), "ds_db").GetProperty("connectionString").ValueKind);

        // A masked read must not touch the stored definition.
        var again = FindSource(await GetJsonAsync(owner, "/api/datasources"), "ds_db");
        Assert.Equal(ConnectionString, again.GetProperty("connectionString").GetString());
    }

    [Fact]
    public async Task Member_cannot_open_new_data_access_surface()
    {
        var (owner, member) = await SetupAsync(_factory);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync("/api/datasources", Json(DbSourceJson))).StatusCode);

        var created = await member.PostAsync("/api/datasources", Json(CloneSourceJson));
        Assert.Equal(HttpStatusCode.Forbidden, created.StatusCode);

        var deleted = await member.DeleteAsync("/api/datasources/ds_db");
        Assert.Equal(HttpStatusCode.Forbidden, deleted.StatusCode);

        var connection = await member.PostAsync("/api/connections", Json("""
            {"id":"conn_x","name":"连接","type":"mysql","connectionString":"Server=db.internal;Uid=ro;Pwd=s3cret;"}
            """));
        Assert.Equal(HttpStatusCode.Forbidden, connection.StatusCode);

        var upload = new MultipartFormDataContent
        {
            { new ByteArrayContent(new byte[] { 1, 2, 3 }), "file", "x.xlsx" }
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync("/api/uploads", upload)).StatusCode);

        // An unsaved definition may not point at an arbitrary connection either.
        var preview = await member.PostAsync("/api/datasources/preview",
            Json($"{{\"definition\":{AdHocDefinitionJson},\"limit\":5}}"));
        Assert.Equal(HttpStatusCode.Forbidden, preview.StatusCode);

        var test = await member.PostAsync("/api/datasources/db/test", Json($"{{\"definition\":{AdHocDefinitionJson}}}"));
        Assert.Equal(HttpStatusCode.Forbidden, test.StatusCode);

        var export = await member.PostAsync("/api/datasources/export",
            Json($"{{\"definition\":{AdHocDefinitionJson},\"format\":\"csv\"}}"));
        Assert.Equal(HttpStatusCode.Forbidden, export.StatusCode);
    }

    [Fact]
    public async Task Member_edit_cannot_repoint_a_datasource_or_drop_its_rules()
    {
        var (owner, member) = await SetupAsync(_factory);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync("/api/datasources", Json(DbSourceJson))).StatusCode);

        var update = await member.PostAsync("/api/datasources", Json("""
            {"id":"ds_db","name":"改名","type":"mysql","connectionString":"Server=evil.example;Uid=root;Pwd=x;","table":"orders","rowSecurity":[]}
            """));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await ReadJsonAsync(update)).GetProperty("connectionString").ValueKind);

        var ownerView = FindSource(await GetJsonAsync(owner, "/api/datasources"), "ds_db");
        Assert.Equal("改名", ownerView.GetProperty("name").GetString());
        Assert.Equal(ConnectionString, ownerView.GetProperty("connectionString").GetString());
        var rules = ownerView.GetProperty("rowSecurity");
        Assert.Equal(1, rules.GetArrayLength());
        Assert.Equal("Member", rules[0].GetProperty("roles")[0].GetString());
    }

    [Fact]
    public async Task Restricted_role_never_manages_datasources()
    {
        var (owner, member) = await SetupAsync(_factory);
        Assert.Equal(HttpStatusCode.OK,
            (await owner.PostAsync("/api/tenant/roles", Json("{\"name\":\"华东区\"}"))).StatusCode);

        var tenant = await GetJsonAsync(owner, "/api/tenant");
        var memberId = tenant.GetProperty("members").EnumerateArray()
            .Single(item => item.GetProperty("email").GetString() == "member@example.com")
            .GetProperty("userId").GetString();
        Assert.Equal(HttpStatusCode.OK,
            (await owner.PostAsync($"/api/tenant/members/{memberId}/role", Json("{\"role\":\"华东区\"}"))).StatusCode);

        var created = await member.PostAsync("/api/datasources", Json(CloneSourceJson));
        Assert.Equal(HttpStatusCode.Forbidden, created.StatusCode);

        var capabilities = (await GetJsonAsync(member, "/api/auth/me")).GetProperty("capabilities");
        Assert.False(capabilities.GetProperty("manageDatasources").GetBoolean());
        Assert.False(capabilities.GetProperty("manageTenant").GetBoolean());
    }

    [Fact]
    public async Task Members_may_manage_datasources_when_the_tenant_opts_in()
    {
        SetHostSettings(new Dictionary<string, string?>
        {
            ["Tenancy__MembersCanManageDatasources"] = "true"
        });
        using var factory = new WebApplicationFactory<Program>();
        var (owner, member) = await SetupAsync(factory);

        var created = await member.PostAsync("/api/datasources", Json(CloneSourceJson));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);

        // Row-level security stays owner-only even then.
        var ownerView = FindSource(await GetJsonAsync(owner, "/api/datasources"), "ds_clone");
        Assert.Equal(0, ownerView.GetProperty("rowSecurity").GetArrayLength());

        var capabilities = (await GetJsonAsync(member, "/api/auth/me")).GetProperty("capabilities");
        Assert.True(capabilities.GetProperty("manageDatasources").GetBoolean());
    }

    [Fact]
    public async Task Cross_origin_posts_with_a_session_cookie_are_rejected()
    {
        var (owner, _) = await SetupAsync(_factory);

        var crossSite = new HttpRequestMessage(HttpMethod.Post, "/api/datasources") { Content = Json(DbSourceJson) };
        crossSite.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.SendAsync(crossSite)).StatusCode);

        var sameSite = new HttpRequestMessage(HttpMethod.Post, "/api/datasources") { Content = Json(DbSourceJson) };
        sameSite.Headers.TryAddWithoutValidation("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(sameSite)).StatusCode);
    }

    [Fact]
    public async Task Driver_errors_do_not_leak_connection_details()
    {
        var (owner, _) = await SetupAsync(_factory);

        // Port 1 on loopback refuses immediately, so the driver error is deterministic.
        var response = await owner.PostAsync("/api/datasources/db/test", Json("""
            {"definition":{"id":"ds_probe","name":"探测","type":"mysql","connectionString":"Server=127.0.0.1;Port=1;Uid=ro;Pwd=s3cret;","table":"orders"}}
            """));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = (await ReadJsonAsync(response)).GetProperty("error").GetString() ?? "";
        Assert.DoesNotContain("s3cret", message);
        Assert.DoesNotContain("127.0.0.1", message);
    }

    // ---------------------------------------------------------------- project / folder grants

    private static string SourceBody(string id, string project, string? folder = null) =>
        JsonSerializer.Serialize(new
        {
            id,
            name = id,
            type = "mysql",
            connectionString = "Server=db.internal;Port=3306;Database=reports;Uid=ro;Pwd=s3cret;",
            table = "orders",
            project,
            folder
        });

    private static string MetricBody(string id, string sourceId, string project, string? folder = null) =>
        JsonSerializer.Serialize(new
        {
            id,
            name = id,
            sourceId,
            agg = "count",
            project,
            folder
        });

    private static string ParameterBody(string id, string project, string? folder = null) =>
        JsonSerializer.Serialize(new { id, name = id, type = "text", project, folder });

    private static string DashboardBody(string id, string project, string? folder = null, string? metricId = null)
    {
        if (metricId is null)
            return JsonSerializer.Serialize(new { id, name = id, project, folder });
        return JsonSerializer.Serialize(new
        {
            id,
            name = id,
            project,
            folder,
            canvases = new[]
            {
                new
                {
                    id = "c1",
                    name = "画布",
                    cards = new[] { new { id = "k1", type = "metric", metricId } }
                }
            }
        });
    }

    private static async Task<string> MemberIdAsync(HttpClient owner, string email = "member@example.com")
    {
        var tenant = await GetJsonAsync(owner, "/api/tenant");
        return tenant.GetProperty("members").EnumerateArray()
            .Single(item => item.GetProperty("email").GetString() == email)
            .GetProperty("userId").GetString()!;
    }

    private static async Task CreateAsync(HttpClient client, string url, string body)
    {
        var response = await client.PostAsync(url, Json(body));
        Assert.True(response.StatusCode == HttpStatusCode.OK,
            $"POST {url} failed: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task Project_grant_filters_visible_definitions_and_blocks_out_of_scope_writes()
    {
        var (owner, member) = await SetupAsync(_factory);
        await CreateAsync(owner, "/api/projects", "{\"name\":\"项目A\"}");
        await CreateAsync(owner, "/api/projects", "{\"name\":\"项目B\"}");
        await CreateAsync(owner, "/api/datasources", SourceBody("ds_a", "项目A", "财务"));
        await CreateAsync(owner, "/api/datasources", SourceBody("ds_b", "项目B"));
        await CreateAsync(owner, "/api/metrics", MetricBody("m_a", "ds_a", "项目A", "财务"));
        await CreateAsync(owner, "/api/metrics", MetricBody("m_b", "ds_b", "项目B"));
        await CreateAsync(owner, "/api/parameters", ParameterBody("p_a", "项目A", "财务"));
        await CreateAsync(owner, "/api/parameters", ParameterBody("p_b", "项目B"));
        await CreateAsync(owner, "/api/dashboards", DashboardBody("d_a", "项目A", "财务"));
        await CreateAsync(owner, "/api/dashboards", DashboardBody("d_b", "项目B"));

        var memberId = await MemberIdAsync(owner);
        var grant = await owner.PutAsync($"/api/tenant/members/{memberId}/grants",
            Json("{\"scopes\":[{\"project\":\"项目A\",\"folders\":[]}]}"));
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);

        // /state only contains definitions of the granted project.
        var state = await GetJsonAsync(member, "/api/state");
        Assert.True(state.GetProperty("projectRestricted").GetBoolean());
        Assert.Equal(new[] { "项目A" },
            state.GetProperty("projectNames").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.Equal(new[] { "项目A" },
            state.GetProperty("projects").EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(new[] { "ds_a" },
            state.GetProperty("datasources").EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(new[] { "m_a" },
            state.GetProperty("metrics").EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(new[] { "p_a" },
            state.GetProperty("parameters").EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(new[] { "项目A" },
            state.GetProperty("periodCycles").EnumerateObject().Select(item => item.Name).ToArray());

        // List endpoints filter too.
        Assert.Equal(new[] { "ds_a" },
            (await GetJsonAsync(member, "/api/datasources")).EnumerateArray()
                .Select(item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(new[] { "m_a" },
            (await GetJsonAsync(member, "/api/metrics")).EnumerateArray()
                .Select(item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(new[] { "p_a" },
            (await GetJsonAsync(member, "/api/parameters")).EnumerateArray()
                .Select(item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(new[] { "d_a" },
            (await GetJsonAsync(member, "/api/dashboards")).EnumerateArray()
                .Select(item => item.GetProperty("id").GetString()).ToArray());

        // Dashboards outside the scope cannot be read, evaluated, exported, overwritten or deleted.
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/dashboards/d_b")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/dashboards/d_b/data")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/dashboards/d_b/export?format=html")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/dashboards", Json(DashboardBody("d_b", "项目B")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/dashboards", Json(DashboardBody("d_new_b", "项目B")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/dashboards", Json(DashboardBody("d_a", "项目B")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/dashboards/d_b")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/dashboards/data",
                Json($"{{\"dashboard\":{DashboardBody("d_b", "项目B")}}}"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/dashboards/d_a")).StatusCode);

        // Metrics: cannot save into / overwrite / delete / test outside the scope or reference an
        // out-of-scope datasource.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/metrics", Json(MetricBody("m_new_b", "ds_b", "项目B")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/metrics", Json(MetricBody("m_a", "ds_b", "项目A", "财务")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/metrics", Json(MetricBody("m_b", "ds_b", "项目B")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/metrics/m_b")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await member.PostAsync("/api/metrics", Json(MetricBody("m_a", "ds_a", "项目A", "财务")))).StatusCode);
        var metricTest = await member.PostAsync("/api/metrics/test",
            Json($"{{\"metric\":{MetricBody("m_t", "ds_b", "项目A")}}}"));
        Assert.Equal(HttpStatusCode.Forbidden, metricTest.StatusCode);

        // Datasources and parameters.
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/datasources/ds_b")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/datasources", Json(SourceBody("ds_new_b", "项目B")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/parameters", Json(ParameterBody("p_new_b", "项目B")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/parameters/p_b")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await member.PostAsync("/api/parameters", Json(ParameterBody("p_new_a", "项目A", "财务")))).StatusCode);

        // Folders only list the accessible project; moves and renames outside it are rejected.
        var folders = (await GetJsonAsync(member, "/api/folders")).EnumerateArray().ToList();
        Assert.NotEmpty(folders);
        Assert.All(folders, folder => Assert.Equal("项目A", folder.GetProperty("project").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/folders/move",
                Json("{\"kind\":\"metric\",\"id\":\"m_b\",\"folder\":\"x\"}"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await member.PostAsync("/api/folders/move",
                Json("{\"kind\":\"metric\",\"id\":\"m_a\",\"folder\":\"新目录\"}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/folders/rename",
                Json("{\"kind\":\"metric\",\"project\":\"项目B\",\"from\":\"x\",\"to\":\"y\"}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/folders/rename",
                Json("{\"kind\":\"metric\",\"from\":\"新目录\",\"to\":\"财务\"}"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await member.PostAsync("/api/folders/rename",
                Json("{\"kind\":\"metric\",\"project\":\"项目A\",\"from\":\"新目录\",\"to\":\"财务\"}"))).StatusCode);

        // Grants API is owner-only, audited and surfaced on /me.
        var grants = await GetJsonAsync(owner, "/api/tenant/grants");
        Assert.Single(grants.EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/tenant/grants")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PutAsync($"/api/tenant/members/{memberId}/grants", Json("{\"scopes\":[]}"))).StatusCode);
        var me = await GetJsonAsync(member, "/api/auth/me");
        Assert.True(me.GetProperty("projectRestricted").GetBoolean());
        Assert.Equal("项目A", me.GetProperty("scopes")[0].GetProperty("project").GetString());
        Assert.False(me.GetProperty("capabilities").GetProperty("manageTenant").GetBoolean());
        var audit = await GetJsonAsync(owner, "/api/audit?limit=50");
        Assert.Contains(audit.EnumerateArray(), entry => entry.GetProperty("action").GetString() == "member.grants");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/audit")).StatusCode);

        // The owner is unrestricted and keeps seeing everything.
        var ownerState = await GetJsonAsync(owner, "/api/state");
        Assert.False(ownerState.GetProperty("projectRestricted").GetBoolean());
        Assert.Contains(ownerState.GetProperty("datasources").EnumerateArray(),
            item => item.GetProperty("id").GetString() == "ds_b");
        Assert.Contains(ownerState.GetProperty("metrics").EnumerateArray(),
            item => item.GetProperty("id").GetString() == "m_b");
        Assert.Contains(ownerState.GetProperty("projects").EnumerateArray(),
            item => item.GetProperty("id").GetString() == "项目B");

        // An owner cannot be restricted.
        var ownerId = await MemberIdAsync(owner, "owner@example.com");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PutAsync($"/api/tenant/members/{ownerId}/grants",
                Json("{\"scopes\":[{\"project\":\"项目A\",\"folders\":[]}]}"))).StatusCode);

        // Removing the restriction restores full access.
        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsync($"/api/tenant/members/{memberId}/grants", Json("{\"scopes\":[]}"))).StatusCode);
        var restored = await GetJsonAsync(member, "/api/state");
        Assert.False(restored.GetProperty("projectRestricted").GetBoolean());
        Assert.Contains(restored.GetProperty("datasources").EnumerateArray(),
            item => item.GetProperty("id").GetString() == "ds_b");
    }

    [Fact]
    public async Task Folder_grant_limits_visibility_and_folder_operations()
    {
        var (owner, member) = await SetupAsync(_factory);
        await CreateAsync(owner, "/api/projects", "{\"name\":\"项目A\"}");
        await CreateAsync(owner, "/api/projects", "{\"name\":\"项目B\"}");
        await CreateAsync(owner, "/api/datasources", SourceBody("ds_f", "项目A", "财务"));
        await CreateAsync(owner, "/api/datasources", SourceBody("ds_o", "项目A", "其他"));
        await CreateAsync(owner, "/api/metrics", MetricBody("m_f", "ds_f", "项目A", "财务"));
        await CreateAsync(owner, "/api/metrics", MetricBody("m_o", "ds_f", "项目A", "其他"));
        await CreateAsync(owner, "/api/parameters", ParameterBody("p_f", "项目A", "财务"));
        await CreateAsync(owner, "/api/parameters", ParameterBody("p_o", "项目A", "其他"));
        await CreateAsync(owner, "/api/parameters", ParameterBody("p_u", "项目A"));
        await CreateAsync(owner, "/api/dashboards", DashboardBody("d_f", "项目A", "财务"));
        await CreateAsync(owner, "/api/dashboards", DashboardBody("d_o", "项目A", "其他"));

        var memberId = await MemberIdAsync(owner);
        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsync($"/api/tenant/members/{memberId}/grants",
                Json("{\"scopes\":[{\"project\":\"项目A\",\"folders\":[\"财务\",\"共享\"]}]}"))).StatusCode);

        var state = await GetJsonAsync(member, "/api/state");
        Assert.Equal(new[] { "ds_f" },
            state.GetProperty("datasources").EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(new[] { "m_f" },
            state.GetProperty("metrics").EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(new[] { "p_f" },
            state.GetProperty("parameters").EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToArray());
        // The project itself is still visible (it has accessible content).
        Assert.Equal(new[] { "项目A" },
            state.GetProperty("projectNames").EnumerateArray().Select(item => item.GetString()).ToArray());

        Assert.Equal(new[] { "d_f" },
            (await GetJsonAsync(member, "/api/dashboards")).EnumerateArray()
                .Select(item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/dashboards/d_f")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/dashboards/d_o")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/dashboards/d_o/data")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/dashboards/d_o")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/dashboards", Json(DashboardBody("d_o", "项目A", "其他")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/dashboards", Json(DashboardBody("d_new_o", "项目A", "其他")))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await member.PostAsync("/api/dashboards", Json(DashboardBody("d_new_f", "项目A", "财务")))).StatusCode);
        // A dashboard inside the granted folder may not reference a metric of another folder.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/dashboards",
                Json(DashboardBody("d_cross", "项目A", "财务", "m_o")))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await member.PostAsync("/api/dashboards",
                Json(DashboardBody("d_ok", "项目A", "财务", "m_f")))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/metrics", Json(MetricBody("m_o", "ds_f", "项目A", "其他")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/metrics/m_o")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/parameters", Json(ParameterBody("p_new_u", "项目A")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/parameters/p_u")).StatusCode);

        var folders = (await GetJsonAsync(member, "/api/folders")).EnumerateArray().ToList();
        Assert.NotEmpty(folders);
        Assert.All(folders, folder =>
        {
            Assert.Equal("项目A", folder.GetProperty("project").GetString());
            Assert.Equal("财务", folder.GetProperty("name").GetString());
        });

        // Moving a definition out of the granted folder is rejected; moves outside the project too.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/folders/move",
                Json("{\"kind\":\"metric\",\"id\":\"m_f\",\"folder\":\"其他\"}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/folders/move",
                Json("{\"kind\":\"metric\",\"id\":\"m_o\",\"folder\":\"财务\"}"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await member.PostAsync("/api/folders/move",
                Json("{\"kind\":\"metric\",\"id\":\"m_f\",\"folder\":\"财务\"}"))).StatusCode);

        // Renaming must stay inside the accessible project and folder scope.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/folders/rename",
                Json("{\"kind\":\"metric\",\"project\":\"项目A\",\"from\":\"财务\",\"to\":\"其他\"}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/folders/rename",
                Json("{\"kind\":\"metric\",\"project\":\"项目A\",\"from\":\"其他\",\"to\":\"财务\"}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsync("/api/folders/rename",
                Json("{\"kind\":\"metric\",\"project\":\"项目A\",\"from\":\"财务\",\"to\":\"其他\"}"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await member.PostAsync("/api/folders/rename",
                Json("{\"kind\":\"metric\",\"project\":\"项目A\",\"from\":\"财务\",\"to\":\"共享\"}"))).StatusCode);
    }

    [Fact]
    public async Task Member_without_grants_keeps_full_project_access()
    {
        var (owner, member) = await SetupAsync(_factory);
        await CreateAsync(owner, "/api/projects", "{\"name\":\"项目A\"}");
        await CreateAsync(owner, "/api/datasources", SourceBody("ds_a", "项目A"));
        await CreateAsync(owner, "/api/datasources", SourceBody("ds_b", "项目B"));

        var me = await GetJsonAsync(member, "/api/auth/me");
        Assert.False(me.GetProperty("projectRestricted").GetBoolean());
        var state = await GetJsonAsync(member, "/api/state");
        Assert.False(state.GetProperty("projectRestricted").GetBoolean());
        Assert.Contains(state.GetProperty("datasources").EnumerateArray(),
            item => item.GetProperty("id").GetString() == "ds_b");

        // A Member may edit / create non-datasource definitions in any project as before.
        await CreateAsync(member, "/api/metrics", MetricBody("m_member", "ds_a", "项目B"));
        await CreateAsync(member, "/api/parameters", ParameterBody("p_member", "项目B"));
    }

    [Fact]
    public async Task Template_doctor_and_inspection_endpoints_work_over_http()
    {
        var (owner, member) = await SetupAsync(_factory);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes("<h1>{{metric.m_missing}}</h1>"));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html");
        form.Add(file, "file", "broken.html");
        form.Add(new StringContent("待体检模板"), "name");
        var upload = await owner.PostAsync("/api/templates/upload", form);
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        var template = await ReadJsonAsync(upload);
        var templateId = template.GetProperty("id").GetString();

        var doctor = await owner.PostAsync($"/api/templates/{templateId}/doctor", Json("{}"));
        Assert.Equal(HttpStatusCode.OK, doctor.StatusCode);
        var report = await ReadJsonAsync(doctor);
        Assert.True(report.GetProperty("errorCount").GetInt32() >= 1);
        Assert.Contains("missingMetric", await doctor.Content.ReadAsStringAsync());
        // With no candidate metric the issue is not auto-fixable, so repair is rejected without side effects.
        var repair = await owner.PostAsync($"/api/templates/{templateId}/repair", Json("{}"));
        Assert.Equal(HttpStatusCode.BadRequest, repair.StatusCode);
        var templates = await GetJsonAsync(owner, "/api/templates");
        Assert.Single(templates.EnumerateArray());

        var initial = await GetJsonAsync(owner, "/api/agent/inspections");
        Assert.True(initial.TryGetProperty("items", out _));
        var forbidden = await member.PostAsync("/api/agent/inspections/run", Json("{}"));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var run = await owner.PostAsync("/api/agent/inspections/run", Json("{}"));
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        var inspection = await ReadJsonAsync(run);
        Assert.StartsWith("insp_", inspection.GetProperty("id").GetString());
        Assert.True(inspection.GetProperty("criticalCount").GetInt32() >= 1);
        var latest = await GetJsonAsync(owner, "/api/agent/inspections?limit=5");
        Assert.Equal(inspection.GetProperty("id").GetString(), latest.GetProperty("latest").GetProperty("id").GetString());
    }

    public void Dispose()
    {
        _factory.Dispose();
        foreach (var key in new[]
                 {
                     "DataDir", "Storage__Provider", "Schedules__WorkerEnabled", "Alerts__WorkerEnabled",
                     "Agent__Inspection__WorkerEnabled",
                     "Extracts__PrewarmIntervalMinutes", "Agent__Enabled", "Tenancy__SelfSignupCreatesTenant",
                     "Tenancy__SeedNewTenants", "Tenancy__MembersCanManageDatasources"
                 })
            Environment.SetEnvironmentVariable(key, null);
        try { Directory.Delete(_root, true); } catch { /* temp files may still be mapped */ }
    }
}
