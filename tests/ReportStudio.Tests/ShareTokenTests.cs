using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

public sealed class ShareTokenTests : IDisposable
{
    private readonly string _root;
    private readonly TenantRegistry _registry;
    private readonly Tenant _tenant;

    public ShareTokenTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "share", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _registry = new TenantRegistry(_root);
        _tenant = _registry.Create("分享租户", seedSamples: false, ownerUserId: "u_owner").Tenant;
    }

    [Fact]
    public void Raw_token_is_only_known_through_its_hash()
    {
        var (raw, hash, prefix) = ShareTokenKeys.CreateRaw();
        Assert.StartsWith("rst_", raw);
        Assert.Equal(prefix, raw[..10]);
        Assert.NotEqual(raw, hash);
        Assert.Equal(hash, ShareTokenKeys.Hash(raw));

        var saved = _registry.SaveShareToken(_tenant.Id, new ShareToken
        {
            Name = "嵌入",
            TokenHash = hash,
            TokenPrefix = prefix,
            ResourceId = "d1",
            Project = "默认项目"
        });
        Assert.NotNull(saved);
        Assert.StartsWith("shr_", saved!.Id);
        Assert.DoesNotContain(raw, File.ReadAllText(Path.Combine(_root, "system", "tenants.json")));

        var match = _registry.ResolveShareToken(raw);
        Assert.NotNull(match);
        Assert.Equal(_tenant.Id, match!.Value.Tenant.Id);
        Assert.Equal(saved.Id, match.Value.Token.Id);
        Assert.Null(_registry.ResolveShareToken("rst_unknown"));
        Assert.Null(_registry.ResolveShareToken(null));
    }

    [Fact]
    public void Revoked_expired_and_disabled_tenant_tokens_do_not_resolve()
    {
        string Save(string name, DateTime? expiresAt = null)
        {
            var (raw, hash, prefix) = ShareTokenKeys.CreateRaw();
            _registry.SaveShareToken(_tenant.Id, new ShareToken
            {
                Name = name,
                TokenHash = hash,
                TokenPrefix = prefix,
                ResourceId = "d1",
                Project = "默认项目",
                ExpiresAt = expiresAt
            });
            return raw;
        }

        var active = Save("active");
        var expired = Save("expired", DateTime.Now.AddMinutes(-1));
        var revoked = Save("revoked");

        Assert.NotNull(_registry.ResolveShareToken(active));
        Assert.Null(_registry.ResolveShareToken(expired));

        var revokedToken = _registry.ShareTokensFor(_tenant.Id).Single(token => token.Name == "revoked");
        Assert.True(_registry.RevokeShareToken(_tenant.Id, revokedToken.Id));
        Assert.Null(_registry.ResolveShareToken(revoked));

        _registry.SetDisabled(_tenant.Id, true);
        Assert.Null(_registry.ResolveShareToken(active));
    }

    [Fact]
    public void Tokens_persist_with_the_tenant()
    {
        var (raw, hash, prefix) = ShareTokenKeys.CreateRaw();
        _registry.SaveShareToken(_tenant.Id, new ShareToken
        {
            Name = "持久化",
            TokenHash = hash,
            TokenPrefix = prefix,
            ResourceId = "d1",
            Project = "项目A",
            RowSecurityRole = "华东区",
            AllowData = false,
            ExpiresAt = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Local)
        });

        var reloaded = new TenantRegistry(_root);
        var token = Assert.Single(reloaded.ShareTokensFor(_tenant.Id));
        Assert.Equal("持久化", token.Name);
        Assert.Equal("项目A", token.Project);
        Assert.Equal("华东区", token.RowSecurityRole);
        Assert.False(token.AllowData);
        Assert.NotNull(reloaded.ResolveShareToken(raw));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }
}
