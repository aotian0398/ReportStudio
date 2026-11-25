using ReportStudio.Storage.Persistence;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// The storage seam: <see cref="TenantRegistry"/> and <see cref="PlatformUserStore"/> write
/// through <see cref="ITenantRepository"/> / <see cref="IPlatformUserRepository"/>, so a
/// different backend (PostgreSQL) can be plugged in without touching the domain code.
/// </summary>
public sealed class RepositoryTests : IDisposable
{
    private readonly string _root;

    public RepositoryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "repos-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void JsonTenantRepository_RoundTripsTenantAndMembers()
    {
        var file = Path.Combine(_root, "tenants.json");
        var repo = new JsonTenantRepository(file);
        var tenant = new Tenant
        {
            Id = "t_a",
            Name = "租户甲",
            KeyHash = "hash",
            KeySalt = "salt",
            KeyPrefix = "rsk_abc",
            JobRetention = 7,
            Disabled = true
        };
        tenant.Members.Add(new TenantMember { UserId = "u_1", Role = TenantRoles.Owner });
        tenant.Members.Add(new TenantMember { UserId = "u_2", Role = TenantRoles.Member });

        repo.Save(tenant);
        var loaded = new JsonTenantRepository(file).Load().Single(t => t.Id == "t_a");

        Assert.Equal("租户甲", loaded.Name);
        Assert.Equal("hash", loaded.KeyHash);
        Assert.Equal("salt", loaded.KeySalt);
        Assert.Equal("rsk_abc", loaded.KeyPrefix);
        Assert.Equal(7, loaded.JobRetention);
        Assert.True(loaded.Disabled);
        Assert.Equal(2, loaded.Members.Count);
        Assert.Equal(TenantRoles.Owner, loaded.Members.Single(m => m.UserId == "u_1").Role);
    }

    [Fact]
    public void JsonTenantRepository_SecondWriterDoesNotDropExistingTenants()
    {
        var file = Path.Combine(_root, "tenants.json");
        var first = new JsonTenantRepository(file);
        var second = new JsonTenantRepository(file);

        first.Save(new Tenant { Id = "t_one", Name = "一" });
        second.Save(new Tenant { Id = "t_two", Name = "二" });

        var ids = new JsonTenantRepository(file).Load().Select(t => t.Id).ToList();
        Assert.Contains("t_one", ids);
        Assert.Contains("t_two", ids);
    }

    [Fact]
    public void JsonPlatformUserRepository_RoundTripsAndUpdates()
    {
        var file = Path.Combine(_root, "platform-users.json");
        var repo = new JsonPlatformUserRepository(file);
        var user = new PlatformUser
        {
            Id = "u_a",
            Email = "a@example.com",
            PasswordHash = "pbkdf2$salt$hash",
            Role = "PlatformAdmin",
            DefaultTenantId = "t_a"
        };
        repo.Save(user);

        user.PasswordHash = "pbkdf2$new$hash";
        user.IsDisabled = true;
        repo.Save(user);

        var loaded = new JsonPlatformUserRepository(file).Load().Single();
        Assert.Equal("pbkdf2$new$hash", loaded.PasswordHash);
        Assert.True(loaded.IsDisabled);
        Assert.Equal("t_a", loaded.DefaultTenantId);
        Assert.Single(new JsonPlatformUserRepository(file).Load());
    }

    [Fact]
    public void JsonPlatformUserRepository_SaveAllReplacesDocument()
    {
        var file = Path.Combine(_root, "platform-users.json");
        var repo = new JsonPlatformUserRepository(file);
        repo.SaveAll(new[]
        {
            new PlatformUser { Id = "u_a", Email = "a@example.com" },
            new PlatformUser { Id = "u_b", Email = "b@example.com" }
        });

        Assert.Equal(2, new JsonPlatformUserRepository(file).Load().Count);
    }

    [Fact]
    public void RegistryWritesThroughTheInjectedRepository_NotJson()
    {
        var repo = new FakeTenantRepository();
        repo.Items.Add(new Tenant { Id = "t_fake", Name = "来自仓储", KeyPrefix = "rsk_x" });

        var registry = new TenantRegistry(_root, repo);

        Assert.NotNull(registry.Find("t_fake"));
        // The bootstrap default tenant is persisted through the repository, not a JSON file.
        Assert.Contains(repo.Items, t => t.Id == TenantRegistry.DefaultTenantId);
        Assert.False(File.Exists(Path.Combine(_root, "system", "tenants.json")));

        var (created, key) = registry.Create("新租户", seedSamples: false);
        Assert.StartsWith("rsk_", key);
        Assert.Equal("新租户", repo.Items.Single(t => t.Id == created.Id).Name);
        Assert.True(registry.Rename(created.Id, "改名后"));
        Assert.Equal("改名后", repo.Items.Single(t => t.Id == created.Id).Name);
    }

    [Fact]
    public void UserStoreWritesThroughTheInjectedRepository()
    {
        var repo = new FakeUserRepository();
        var store = new PlatformUserStore(repo);

        var (user, _) = store.Create("new@example.com", "secret1", "User", null);
        Assert.Single(repo.Items);
        Assert.Equal(user.Id, repo.Items[0].Id);

        Assert.True(store.SetDefaultTenant(user.Id, "t_x"));
        Assert.Equal("t_x", repo.Items.Single().DefaultTenantId);

        // A store built on the same repository sees the saved account.
        var other = new PlatformUserStore(repo);
        Assert.NotNull(other.FindByEmail("new@example.com"));
    }

    private sealed class FakeTenantRepository : ITenantRepository
    {
        public List<Tenant> Items { get; } = new();

        public IReadOnlyList<Tenant> Load() => Items.ToList();

        public void Save(Tenant tenant)
        {
            var index = Items.FindIndex(t => string.Equals(t.Id, tenant.Id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) Items[index] = tenant;
            else Items.Add(tenant);
        }

        public void SaveAll(IReadOnlyList<Tenant> tenants)
        {
            Items.Clear();
            Items.AddRange(tenants);
        }
    }

    private sealed class FakeUserRepository : IPlatformUserRepository
    {
        public List<PlatformUser> Items { get; } = new();

        public IReadOnlyList<PlatformUser> Load() => Items.ToList();

        public void Save(PlatformUser user)
        {
            var index = Items.FindIndex(u => u.Id == user.Id);
            if (index >= 0) Items[index] = user;
            else Items.Add(user);
        }

        public void SaveAll(IReadOnlyList<PlatformUser> users)
        {
            Items.Clear();
            Items.AddRange(users);
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* temp files may still be mapped */ }
    }
}
