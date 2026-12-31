using System.Text.Json;
using ReportStudio.Features;
using ReportStudio.Storage;
using Xunit;

namespace ReportStudio.Tests;

public sealed class FeatureFlagTests : IDisposable
{
    private readonly string _root;
    private readonly string _file;

    public FeatureFlagTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "features", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _file = Path.Combine(_root, "features.json");
    }

    [Fact]
    public void Catalog_flags_have_complete_lifecycle_metadata()
    {
        Assert.NotEmpty(FeatureCatalog.All);
        Assert.Empty(FeatureCatalog.Validate(DateTime.UtcNow));

        // An expired flag is reported so the next CI run after the expiry date forces a cleanup.
        var farFuture = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var problems = FeatureCatalog.Validate(farFuture);
        Assert.Contains(problems, problem => problem.Contains("expired", StringComparison.Ordinal));
    }

    [Fact]
    public void Catalog_matches_the_checked_in_manifest()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "docs", "features.json");
        Assert.True(File.Exists(path), $"Missing manifest: {path}");
        var manifest = JsonSerializer.Deserialize<List<FeatureFlagDefinition>>(File.ReadAllText(path), Json.Options);
        Assert.NotNull(manifest);
        Assert.Equal(FeatureCatalog.All.Count, manifest!.Count);
        foreach (var expected in FeatureCatalog.All)
        {
            var actual = Assert.Single(manifest, item => item.Key == expected.Key);
            Assert.Equal(expected.Name, actual.Name);
            Assert.Equal(expected.Description, actual.Description);
            Assert.Equal(expected.DefaultEnabled, actual.DefaultEnabled);
            Assert.Equal(expected.Owner, actual.Owner);
            Assert.Equal(expected.CreatedAt.ToUniversalTime(), actual.CreatedAt.ToUniversalTime());
            Assert.Equal(expected.ExpiresAt?.ToUniversalTime(), actual.ExpiresAt?.ToUniversalTime());
            Assert.Equal(expected.Cleanup, actual.Cleanup);
        }
    }

    [Fact]
    public void Defaults_and_overrides_are_evaluated_per_flag()
    {
        var service = new FeatureFlagService(new JsonFeatureFlagRepository(_file));

        Assert.True(service.IsEnabled("ui.datasource-batch-match"));
        Assert.False(service.IsEnabled("notify.webhooks"));
        Assert.False(service.IsEnabled("does.not.exist"));

        var list = service.List();
        Assert.Equal(FeatureCatalog.All.Count, list.Count);
        var webhooks = Assert.Single(list, item => item.Key == "notify.webhooks");
        Assert.False(webhooks.Enabled);
        Assert.False(webhooks.Expired);
        Assert.False(string.IsNullOrWhiteSpace(webhooks.Owner));
        Assert.False(string.IsNullOrWhiteSpace(webhooks.Cleanup));
    }

    [Fact]
    public void SetEnabled_persists_override_with_actor_and_timestamp()
    {
        var now = new DateTimeOffset(2026, 12, 27, 8, 30, 0, TimeSpan.Zero);
        var clock = new FixedClock(now);
        var service = new FeatureFlagService(new JsonFeatureFlagRepository(_file), clock);

        Assert.Null(service.SetEnabled("does.not.exist", true, "admin@example.com"));
        Assert.Null(service.SetEnabled(null, true, "admin@example.com"));

        var updated = service.SetEnabled("notify.webhooks", true, "admin@example.com");
        Assert.NotNull(updated);
        Assert.True(updated!.Enabled);
        Assert.False(updated.DefaultEnabled);
        Assert.Equal("admin@example.com", updated.UpdatedBy);
        Assert.Equal(now.UtcDateTime, updated.UpdatedAt);
        Assert.True(service.IsEnabled("notify.webhooks"));

        // A fresh service over the same repository sees the persisted override.
        var reloaded = new FeatureFlagService(new JsonFeatureFlagRepository(_file), clock);
        Assert.True(reloaded.IsEnabled("notify.webhooks"));
        var state = reloaded.Get("notify.webhooks");
        Assert.NotNull(state);
        Assert.Equal("admin@example.com", state!.UpdatedBy);
        Assert.True(File.Exists(_file));

        // Toggling back is persisted too, and an explicit default does not override another flag.
        reloaded.SetEnabled("notify.webhooks", false, "admin@example.com");
        Assert.False(new FeatureFlagService(new JsonFeatureFlagRepository(_file)).IsEnabled("notify.webhooks"));
        Assert.True(new FeatureFlagService(new JsonFeatureFlagRepository(_file)).IsEnabled("charts.registry"));
    }

    [Fact]
    public void Configured_defaults_apply_below_persisted_overrides()
    {
        var configured = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["connectors.enterprise"] = true,
            ["charts.registry"] = false,
            ["unknown.flag"] = true
        };
        var service = new FeatureFlagService(new JsonFeatureFlagRepository(_file), configuredDefaults: configured);

        Assert.True(service.IsEnabled("connectors.enterprise"));
        Assert.False(service.IsEnabled("charts.registry"));
        Assert.False(service.IsEnabled("notify.webhooks")); // falls back to the catalog default
        var state = service.Get("connectors.enterprise");
        Assert.NotNull(state);
        Assert.True(state!.Enabled);
        Assert.True(state.DefaultEnabled);

        // An admin-API override persisted in the repository wins over the configuration default.
        service.SetEnabled("connectors.enterprise", false, "admin@example.com");
        Assert.False(service.IsEnabled("connectors.enterprise"));
        var reloaded = new FeatureFlagService(new JsonFeatureFlagRepository(_file), configuredDefaults: configured);
        Assert.False(reloaded.IsEnabled("connectors.enterprise"));
        Assert.True(reloaded.Get("connectors.enterprise")!.DefaultEnabled);
    }

    [Fact]
    public void Expired_flag_is_flagged_in_state()
    {
        var afterExpiry = new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var service = new FeatureFlagService(new JsonFeatureFlagRepository(_file), new FixedClock(afterExpiry));
        Assert.All(service.List(), item => Assert.True(item.Expired));
    }

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public FixedClock(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }
}
