using Npgsql;
using ReportStudio.Storage.Persistence.Postgres;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// PostgreSQL backend tests for tenant metadata. They only run when <c>RS_TEST_PG</c> holds a
/// connection string (point it at a scratch database, e.g. <c>report_studio_tests</c>);
/// otherwise every test returns immediately so <c>dotnet test</c> stays green without a database.
/// </summary>
public sealed class PostgresRepositoryTests : IDisposable
{
    private const string EnvVar = "RS_TEST_PG";
    private static readonly string? Connection = Environment.GetEnvironmentVariable(EnvVar);

    private readonly PostgresDatabase? _db;
    private readonly List<string> _tenantIds = new();
    private readonly List<string> _userIds = new();

    public PostgresRepositoryTests()
    {
        if (string.IsNullOrWhiteSpace(Connection)) return;
        _db = new PostgresDatabase(Connection!);
    }

    [Fact]
    public void TenantRoundTripsThroughPostgres()
    {
        if (_db is null) return;

        var id = NewTenantId();
        var tenant = new Tenant
        {
            Id = id,
            Name = "PG 租户",
            KeyHash = "hash-a",
            KeySalt = "salt-a",
            KeyPrefix = "rsk_abcdef",
            JobRetention = 9
        };
        tenant.Members.Add(new TenantMember { UserId = "u_owner", Role = TenantRoles.Owner });
        tenant.Members.Add(new TenantMember { UserId = "u_member", Role = TenantRoles.Member });
        tenant.CustomRoles.Add(new TenantRoleDefinition { Name = "华东区" });
        tenant.Members.Add(new TenantMember { UserId = "u_east", Role = "华东区" });

        new PostgresTenantRepository(_db).Save(tenant);

        var loaded = LoadTenant(id);
        Assert.Equal("PG 租户", loaded.Name);
        Assert.Equal("hash-a", loaded.KeyHash);
        Assert.Equal("salt-a", loaded.KeySalt);
        Assert.Equal("rsk_abcdef", loaded.KeyPrefix);
        Assert.Equal(9, loaded.JobRetention);
        Assert.False(loaded.Disabled);
        Assert.Equal(3, loaded.Members.Count);
        Assert.Equal(TenantRoles.Owner, loaded.Members.Single(m => m.UserId == "u_owner").Role);
        Assert.Equal("华东区", loaded.CustomRoles.Single().Name);
        Assert.Equal("华东区", loaded.Members.Single(m => m.UserId == "u_east").Role);
        Assert.True(Math.Abs((loaded.CreatedAt - tenant.CreatedAt).TotalSeconds) < 2);
    }

    [Fact]
    public void SavingTenantReplacesMemberships()
    {
        if (_db is null) return;

        var repo = new PostgresTenantRepository(_db);
        var id = NewTenantId();
        var tenant = new Tenant { Id = id, Name = "成员替换", KeyPrefix = "rsk_x" };
        tenant.Members.Add(new TenantMember { UserId = "u_a", Role = TenantRoles.Owner });
        tenant.Members.Add(new TenantMember { UserId = "u_b", Role = TenantRoles.Member });
        repo.Save(tenant);

        tenant.Members.RemoveAll(m => m.UserId == "u_b");
        tenant.Members.Single(m => m.UserId == "u_a").Role = TenantRoles.Member;
        repo.Save(tenant);

        var loaded = LoadTenant(id);
        Assert.Single(loaded.Members);
        Assert.Equal(TenantRoles.Member, loaded.Members[0].Role);
    }

    [Fact]
    public void KeyRotationAndDisablePersist()
    {
        if (_db is null) return;

        var repo = new PostgresTenantRepository(_db);
        var id = NewTenantId();
        var tenant = new Tenant { Id = id, Name = "轮换", KeyHash = "old", KeySalt = "s1", KeyPrefix = "rsk_old" };
        repo.Save(tenant);

        tenant.KeyHash = "new";
        tenant.KeySalt = "s2";
        tenant.KeyPrefix = "rsk_new";
        tenant.Disabled = true;
        repo.Save(tenant);

        var loaded = LoadTenant(id);
        Assert.Equal("new", loaded.KeyHash);
        Assert.Equal("s2", loaded.KeySalt);
        Assert.Equal("rsk_new", loaded.KeyPrefix);
        Assert.True(loaded.Disabled);
    }

    [Fact]
    public void PlatformUserRoundTrips()
    {
        if (_db is null) return;

        var repo = new PostgresPlatformUserRepository(_db);
        var id = NewUserId();
        var user = new PlatformUser
        {
            Id = id,
            Email = id + "@example.com",
            PasswordHash = "pbkdf2$salt$hash",
            Role = "PlatformAdmin",
            DefaultTenantId = "t_default"
        };
        repo.Save(user);

        user.PasswordHash = "pbkdf2$salt$new";
        user.IsDisabled = true;
        user.DefaultTenantId = null;
        repo.Save(user);

        var loaded = new PostgresPlatformUserRepository(_db).Load().Single(u => u.Id == id);
        Assert.Equal(id + "@example.com", loaded.Email);
        Assert.Equal("pbkdf2$salt$new", loaded.PasswordHash);
        Assert.Equal("PlatformAdmin", loaded.Role);
        Assert.True(loaded.IsDisabled);
        Assert.Null(loaded.DefaultTenantId);
    }

    [Fact]
    public void SecondInstanceSeesWritesFromTheFirst()
    {
        if (_db is null) return;

        var id = NewTenantId();
        var first = new PostgresTenantRepository(_db);
        var second = new PostgresTenantRepository(_db);

        first.Save(new Tenant { Id = id, Name = "跨实例", KeyPrefix = "rsk_shared" });

        Assert.Contains(second.Load(), t => t.Id == id);
    }

    [Fact]
    public void ProjectGrantsRoundTripThroughPostgres()
    {
        if (_db is null) return;

        var id = NewTenantId();
        var tenant = new Tenant { Id = id, Name = "项目授权", KeyPrefix = "rsk_grant" };
        tenant.ProjectGrants.Add(new TenantProjectGrant
        {
            UserId = "u_member",
            Scopes = new List<TenantProjectScope>
            {
                new() { Project = "项目A", Folders = new List<string> { "财务", "共享" } },
                new() { Project = "项目B", Folders = new List<string>() }
            }
        });

        new PostgresTenantRepository(_db).Save(tenant);

        var loaded = LoadTenant(id);
        var grant = Assert.Single(loaded.ProjectGrants);
        Assert.Equal("u_member", grant.UserId);
        Assert.Equal(2, grant.Scopes.Count);
        Assert.Equal(new[] { "财务", "共享" },
            grant.Scopes.Single(scope => scope.Project == "项目A").Folders);
        Assert.Empty(grant.Scopes.Single(scope => scope.Project == "项目B").Folders);
    }

    [Fact]
    public void NotificationSubscriptionsRoundTripThroughPostgres()
    {
        if (_db is null) return;

        var id = NewTenantId();
        var tenant = new Tenant { Id = id, Name = "通知订阅", KeyPrefix = "rsk_ntf" };
        tenant.NotificationSubscriptions.Add(new ReportStudio.Notifications.NotificationSubscription
        {
            Id = "ntf_ops",
            Name = "运维群",
            Channel = "dingtalk",
            Enabled = true,
            WebhookUrl = "https://oapi.dingtalk.com/robot/send?access_token=tok",
            Secret = "SEC1",
            Events = new List<string> { "report", "alert" },
            Headers = new Dictionary<string, string> { ["X-Trace"] = "t1" }
        });

        new PostgresTenantRepository(_db).Save(tenant);

        var loaded = Assert.Single(LoadTenant(id).NotificationSubscriptions);
        Assert.Equal("ntf_ops", loaded.Id);
        Assert.Equal("运维群", loaded.Name);
        Assert.Equal("dingtalk", loaded.Channel);
        Assert.Equal("https://oapi.dingtalk.com/robot/send?access_token=tok", loaded.WebhookUrl);
        Assert.Equal("SEC1", loaded.Secret);
        Assert.Equal(new[] { "report", "alert" }, loaded.Events);
        Assert.Equal("t1", loaded.Headers["X-Trace"]);
    }

    private Tenant LoadTenant(string id) =>
        new PostgresTenantRepository(_db!).Load().Single(t => t.Id == id);

    private string NewTenantId()
    {
        var id = "t_test_" + Guid.NewGuid().ToString("N")[..10];
        _tenantIds.Add(id);
        return id;
    }

    private string NewUserId()
    {
        var id = "u_test_" + Guid.NewGuid().ToString("N")[..10];
        _userIds.Add(id);
        return id;
    }

    public void Dispose()
    {
        if (_db is null) return;
        try
        {
            using var connection = _db.Open();
            foreach (var id in _tenantIds.Concat(_userIds))
            {
                var table = id.StartsWith("t_test_", StringComparison.Ordinal) ? "tenant" : "platform_user";
                using var command = new NpgsqlCommand($"delete from {table} where id = @id", connection);
                command.Parameters.AddWithValue("@id", id);
                command.ExecuteNonQuery();
            }
        }
        catch
        {
            // Cleanup is best effort: leftover rows use unique ids and do not affect other tests.
        }
    }
}
