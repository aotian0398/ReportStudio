using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReportStudio.Notifications;
using ReportStudio.Storage;
using Xunit;

namespace ReportStudio.Tests;

public sealed class NotificationTests : IDisposable
{
    private readonly string _root;
    private readonly AppPaths _paths;
    private readonly DateTime _now = new(2026, 12, 27, 10, 0, 0, DateTimeKind.Local);

    public NotificationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "notify", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "reports"));
        _paths = new AppPaths(Path.Combine(_root, "data"));
        Directory.CreateDirectory(_paths.ReportsDir);
    }

    private NotificationSendContext Context(FakeHttp? http, NotifyOptions? options = null) => new()
    {
        Options = options ?? new NotifyOptions(),
        Paths = _paths,
        Http = http is null ? null : new HttpClient(http),
        Clock = () => _now
    };

    private static NotificationPayload Payload() => new()
    {
        Event = "report",
        Subject = "月度报告 · 2026-11",
        Text = "模板：月度报告\n输出文件：Word",
        Markdown = "**月度报告 已生成**\n> 输出文件：Word",
        LinkUrl = "https://reports.example.com",
        Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["period"] = "2026-11" },
        Files = new List<string> { "report.docx" },
        At = new DateTime(2026, 12, 27, 9, 30, 0, DateTimeKind.Local)
    };

    // ---------------------------------------------------------------- rules / legacy

    [Theory]
    [InlineData("mail", "email")]
    [InlineData("weixin", "wecom")]
    [InlineData("dingding", "dingtalk")]
    [InlineData("lark", "feishu")]
    [InlineData("generic", "webhook")]
    [InlineData("unknown", "")]
    public void Channel_aliases_normalize(string input, string expected)
    {
        Assert.Equal(expected, NotificationChannels.Normalize(input));
    }

    [Fact]
    public void Channel_rules_enforce_provider_hosts()
    {
        Assert.Null(NotificationChannelRules.ValidateUrl("wecom", "https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=1"));
        Assert.NotNull(NotificationChannelRules.ValidateUrl("wecom", "https://evil.example.com/hook"));
        Assert.NotNull(NotificationChannelRules.ValidateUrl("wecom", "http://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=1"));
        Assert.Null(NotificationChannelRules.ValidateUrl("dingtalk", "https://oapi.dingtalk.com/robot/send?access_token=abc"));
        Assert.NotNull(NotificationChannelRules.ValidateUrl("dingtalk", "https://example.com/robot/send"));
        Assert.Null(NotificationChannelRules.ValidateUrl("feishu", "https://open.feishu.cn/open-apis/bot/v2/hook/abc"));
        Assert.Null(NotificationChannelRules.ValidateUrl("feishu", "https://open.larksuite.com/open-apis/bot/v2/hook/abc"));
        Assert.NotNull(NotificationChannelRules.ValidateUrl("feishu", "https://example.com/hook"));
        Assert.Null(NotificationChannelRules.ValidateUrl("webhook", "http://127.0.0.1:9000/hook"));
        Assert.NotNull(NotificationChannelRules.ValidateUrl("webhook", "ftp://example.com/hook"));
        Assert.NotNull(NotificationChannelRules.ValidateUrl("webhook", "not a url"));
    }

    [Fact]
    public void Legacy_fields_and_configured_subscriptions_resolve_by_id()
    {
        var configured = new List<NotificationSubscription>
        {
            new() { Id = "ops", Name = "运维群", Channel = "dingtalk", WebhookUrl = "https://oapi.dingtalk.com/robot/send?access_token=1" },
            new() { Id = "off", Name = "停用", Channel = "webhook", Enabled = false, WebhookUrl = "https://example.com/hook" }
        };
        var legacy = NotificationSubscriptions.FromLegacy(new[] { "a@example.com", "a@example.com", " " }, new[] { "https://qyapi.weixin.qq.com/x" });

        var resolved = NotificationSubscriptions.Resolve(configured, new[] { "OPS", "missing", "off" }, legacy);

        Assert.Equal(new[] { "ops", "off", "legacy:email", "legacy:wecom:0" }, resolved.Select(item => item.Id).ToArray());
        Assert.Equal(new[] { "a@example.com" }, resolved.Single(item => item.Id == "legacy:email").Emails);
        Assert.Equal("wecom", resolved.Single(item => item.Id == "legacy:wecom:0").Channel);
    }

    // ---------------------------------------------------------------- handlers

    [Fact]
    public async Task WeCom_handler_posts_markdown_and_reports_provider_errors()
    {
        var http = new FakeHttp(_ => (HttpStatusCode.OK, "{\"errcode\":0,\"errmsg\":\"ok\"}"));
        var handler = new WeComNotificationHandler();
        var subscription = new NotificationSubscription { Channel = "wecom", WebhookUrl = "https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=k" };

        var result = await handler.SendAsync(Payload(), subscription, Context(http));
        Assert.True(result.Ok);
        var request = Assert.Single(http.Requests);
        Assert.Equal(subscription.WebhookUrl, request.Url);
        using (var body = JsonDocument.Parse(request.Body))
        {
            Assert.Equal("markdown", body.RootElement.GetProperty("msgtype").GetString());
            Assert.Equal(Payload().EffectiveMarkdown(), body.RootElement.GetProperty("markdown").GetProperty("content").GetString());
        }

        var failing = new FakeHttp(_ => (HttpStatusCode.OK, "{\"errcode\":93000,\"errmsg\":\"invalid webhook url\"}"));
        var failed = await handler.SendAsync(Payload(), subscription, Context(failing));
        Assert.False(failed.Ok);
        Assert.Contains("93000", failed.Error);
    }

    [Fact]
    public async Task DingTalk_handler_signs_url_and_posts_markdown()
    {
        var http = new FakeHttp(_ => (HttpStatusCode.OK, "{\"errcode\":0,\"errmsg\":\"ok\"}"));
        var handler = new DingTalkNotificationHandler();
        var subscription = new NotificationSubscription
        {
            Channel = "dingtalk",
            WebhookUrl = "https://oapi.dingtalk.com/robot/send?access_token=tok",
            Secret = "SECtest"
        };

        var result = await handler.SendAsync(Payload(), subscription, Context(http));
        Assert.True(result.Ok);

        var request = Assert.Single(http.Requests);
        var timestamp = new DateTimeOffset(_now).ToUnixTimeMilliseconds();
        var expectedSign = Convert.ToBase64String(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes("SECtest"), Encoding.UTF8.GetBytes($"{timestamp}\nSECtest")));
        Assert.StartsWith("https://oapi.dingtalk.com/robot/send?access_token=tok&timestamp=", request.Url);
        Assert.Contains($"&timestamp={timestamp}&sign={Uri.EscapeDataString(expectedSign)}", request.Url);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal("markdown", body.RootElement.GetProperty("msgtype").GetString());
        Assert.Equal("月度报告 · 2026-11", body.RootElement.GetProperty("markdown").GetProperty("title").GetString());
        Assert.Equal(Payload().EffectiveMarkdown(), body.RootElement.GetProperty("markdown").GetProperty("text").GetString());

        var failing = new FakeHttp(_ => (HttpStatusCode.OK, "{\"errcode\":310000,\"errmsg\":\"sign not match\"}"));
        var failed = await handler.SendAsync(Payload(), subscription, Context(failing));
        Assert.False(failed.Ok);
        Assert.Contains("310000", failed.Error);
    }

    [Fact]
    public async Task Feishu_handler_posts_interactive_card_with_signature()
    {
        var http = new FakeHttp(_ => (HttpStatusCode.OK, "{\"code\":0,\"msg\":\"success\"}"));
        var handler = new FeishuNotificationHandler();
        var subscription = new NotificationSubscription
        {
            Channel = "feishu",
            WebhookUrl = "https://open.feishu.cn/open-apis/bot/v2/hook/abc",
            Secret = "feishu-secret"
        };

        var result = await handler.SendAsync(Payload(), subscription, Context(http));
        Assert.True(result.Ok);

        var request = Assert.Single(http.Requests);
        using var body = JsonDocument.Parse(request.Body);
        var root = body.RootElement;
        Assert.Equal("interactive", root.GetProperty("msg_type").GetString());
        var card = root.GetProperty("card");
        Assert.Equal("月度报告 · 2026-11", card.GetProperty("header").GetProperty("title").GetProperty("content").GetString());
        Assert.Equal(Payload().EffectiveMarkdown(), card.GetProperty("elements")[0].GetProperty("content").GetString());

        var timestamp = new DateTimeOffset(_now).ToUnixTimeSeconds().ToString();
        var expected = Convert.ToBase64String(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes($"{timestamp}\nfeishu-secret"), Array.Empty<byte>()));
        Assert.Equal(timestamp, root.GetProperty("timestamp").GetString());
        Assert.Equal(expected, root.GetProperty("sign").GetString());

        var failing = new FakeHttp(_ => (HttpStatusCode.OK, "{\"code\":19021,\"msg\":\"sign match fail\"}"));
        var failed = await handler.SendAsync(Payload(), subscription, Context(failing));
        Assert.False(failed.Ok);
        Assert.Contains("19021", failed.Error);
    }

    [Fact]
    public async Task Webhook_handler_posts_json_with_headers_token_and_signature()
    {
        var http = new FakeHttp(_ => (HttpStatusCode.OK, "{\"ok\":true}"));
        var handler = new GenericWebhookNotificationHandler();
        var subscription = new NotificationSubscription
        {
            Channel = "webhook",
            WebhookUrl = "https://hooks.example.com/notify",
            Token = "tok-123",
            Secret = "whsec",
            Headers = new Dictionary<string, string> { ["X-Trace"] = "trace-1" }
        };

        var result = await handler.SendAsync(Payload(), subscription, Context(http));
        Assert.True(result.Ok);

        var request = Assert.Single(http.Requests);
        Assert.Equal("Bearer tok-123", request.Authorization);
        Assert.Equal("trace-1", request.Headers["X-Trace"]);
        var expectedSignature = "sha256=" + Convert.ToHexString(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes("whsec"), Encoding.UTF8.GetBytes(request.Body))).ToLowerInvariant();
        Assert.Equal(expectedSignature, request.Headers["X-ReportStudio-Signature"]);

        using var body = JsonDocument.Parse(request.Body);
        var root = body.RootElement;
        Assert.Equal("report", root.GetProperty("event").GetString());
        Assert.Equal("月度报告 · 2026-11", root.GetProperty("subject").GetString());
        Assert.Equal("ReportStudio", root.GetProperty("source").GetString());
        Assert.Equal("https://reports.example.com", root.GetProperty("linkUrl").GetString());
        Assert.Equal("2026-11", root.GetProperty("fields").GetProperty("period").GetString());
        Assert.Equal("report.docx", root.GetProperty("files")[0].GetString());
        Assert.Equal(Payload().EffectiveMarkdown(), root.GetProperty("markdown").GetString());

        var failing = new FakeHttp(_ => (HttpStatusCode.BadGateway, "nope"));
        var failed = await handler.SendAsync(Payload(), subscription, Context(failing));
        Assert.False(failed.Ok);
        Assert.Equal(502, failed.StatusCode);
        Assert.Contains("502", failed.Error);
    }

    [Fact]
    public async Task Email_handler_attaches_report_files_and_skips_without_smtp()
    {
        var file = Path.Combine(_paths.ReportsDir, "report.docx");
        await File.WriteAllBytesAsync(file, new byte[] { 1, 2, 3, 4 });
        var options = new NotifyOptions { Host = "smtp.example.com", From = "noreply@example.com" };

        using (var message = EmailNotificationHandler.BuildMessage(Payload(), new[] { "ops@example.com" }, options, _paths))
        {
            Assert.Equal("noreply@example.com", message.From!.Address);
            Assert.Equal("ops@example.com", message.To.Single().Address);
            Assert.Equal("月度报告 · 2026-11", message.Subject);
            Assert.Contains("模板：月度报告", message.Body);
            Assert.Contains("https://reports.example.com", message.Body);
            Assert.Single(message.Attachments);
            Assert.Equal("report.docx", message.Attachments[0].Name);
        }

        var handler = new EmailNotificationHandler();
        var skipped = await handler.SendAsync(Payload(),
            new NotificationSubscription { Channel = "email", Emails = new List<string> { "ops@example.com" } },
            Context(null, new NotifyOptions()));
        Assert.False(skipped.Ok);
        Assert.True(skipped.Skipped);
        Assert.Equal("smtp-not-configured", skipped.Detail);

        var noRecipients = await handler.SendAsync(Payload(),
            new NotificationSubscription { Channel = "email" }, Context(null, options));
        Assert.True(noRecipients.Skipped);
        Assert.Equal("no-recipients", noRecipients.Detail);
    }

    // ---------------------------------------------------------------- dispatcher

    [Fact]
    public async Task Dispatcher_skips_disabled_and_filtered_subscriptions_and_isolates_failures()
    {
        var http = new FakeHttp(request => request.Url.Contains("fail", StringComparison.Ordinal)
            ? (HttpStatusCode.InternalServerError, "boom")
            : (HttpStatusCode.OK, "{\"errcode\":0}"));
        var dispatcher = new NotificationDispatcher(new INotificationHandler[]
        {
            new WeComNotificationHandler(),
            new DingTalkNotificationHandler(),
            new GenericWebhookNotificationHandler()
        });
        var subscriptions = new List<NotificationSubscription>
        {
            new() { Id = "disabled", Channel = "wecom", Enabled = false, WebhookUrl = "https://qyapi.weixin.qq.com/x" },
            new() { Id = "alerts-only", Channel = "wecom", Events = new List<string> { "alert" }, WebhookUrl = "https://qyapi.weixin.qq.com/x" },
            new() { Id = "failing", Channel = "webhook", WebhookUrl = "https://hooks.example.com/fail" },
            new() { Id = "ok", Channel = "dingtalk", WebhookUrl = "https://oapi.dingtalk.com/robot/send?access_token=1" },
            new() { Id = "unknown", Channel = "carrier-pigeon", WebhookUrl = "https://example.com" }
        };

        var results = await dispatcher.DispatchAsync(Payload(), subscriptions, Context(http));

        Assert.Equal(5, results.Count);
        Assert.True(results.Single(item => item.SubscriptionId == "disabled").Skipped);
        Assert.True(results.Single(item => item.SubscriptionId == "alerts-only").Skipped);
        Assert.False(results.Single(item => item.SubscriptionId == "failing").Ok);
        Assert.True(results.Single(item => item.SubscriptionId == "ok").Ok);
        Assert.False(results.Single(item => item.SubscriptionId == "unknown").Ok);
        Assert.NotNull(results.Single(item => item.SubscriptionId == "unknown").Error);
        // The failing webhook did not prevent the DingTalk delivery that follows it.
        Assert.Contains(http.Requests, request => request.Url.StartsWith("https://oapi.dingtalk.com/", StringComparison.Ordinal));
        Assert.DoesNotContain(http.Requests, request => request.Url.Contains("qyapi.weixin.qq.com", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- fakes

    private sealed class FakeHttp : HttpMessageHandler
    {
        private readonly Func<CapturedRequest, (HttpStatusCode Status, string Body)> _respond;
        public FakeHttp(Func<CapturedRequest, (HttpStatusCode Status, string Body)> respond) => _respond = respond;
        public List<CapturedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = request.Headers.ToDictionary(pair => pair.Key, pair => string.Join(",", pair.Value),
                StringComparer.OrdinalIgnoreCase);
            var captured = new CapturedRequest(request.RequestUri!.ToString(), body,
                headers.TryGetValue("Authorization", out var authorization) ? authorization : null, headers);
            Requests.Add(captured);
            var (status, responseBody) = _respond(captured);
            return new HttpResponseMessage(status) { Content = new StringContent(responseBody, Encoding.UTF8, "application/json") };
        }
    }

    private sealed record CapturedRequest(string Url, string Body, string? Authorization, Dictionary<string, string> Headers);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }
}
