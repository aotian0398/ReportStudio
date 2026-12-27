using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using ReportStudio.Models;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Project / folder scopes for members: <see cref="TenantRegistry"/> persistence and the
/// <see cref="TenantAuthorization"/> capability + scope rules used by the API endpoints.
/// </summary>
public sealed class ProjectGrantTests : IDisposable
{
    private readonly string _root;
    private readonly TenantRegistry _registry;
    private readonly Tenant _tenant;

    public ProjectGrantTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "grants", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _registry = new TenantRegistry(_root);
        _tenant = _registry.Create("授权租户", seedSamples: false, ownerUserId: "u_owner").Tenant;
        Assert.True(_registry.AddMember(_tenant.Id, "u_member", TenantRoles.Member));
    }

    // ---------------------------------------------------------------- registry

    [Fact]
    public void SetGrants_Normalizes_Merges_And_Persists_Scopes()
    {
        Assert.False(_registry.SetGrants(_tenant.Id, "u_missing", new[] { new TenantProjectScope { Project = "A" } }));

        var saved = _registry.SetGrants(_tenant.Id, "u_member", new[]
        {
            new TenantProjectScope { Project = " 项目A ", Folders = new List<string> { " 财务 ", "", "财务" } },
            new TenantProjectScope { Project = "项目A", Folders = new List<string> { "其他" } },
            new TenantProjectScope { Project = "项目B", Folders = new List<string> { " 财务 " } }
        });
        Assert.True(saved);

        var scopes = _registry.GrantsFor(_tenant.Id, "u_member");
        Assert.Equal(2, scopes.Count);
        var projectA = scopes.Single(scope => scope.Project == "项目A");
        Assert.Equal(new[] { "", "其他", "财务" }, projectA.Folders.OrderBy(folder => folder, StringComparer.Ordinal).ToArray());
        var projectB = scopes.Single(scope => scope.Project == "项目B");
        Assert.Equal(new[] { "财务" }, projectB.Folders);

        // A whole-project scope (empty folder list) wins over folder-only scopes for the same project.
        _registry.SetGrants(_tenant.Id, "u_member", new[]
        {
            new TenantProjectScope { Project = "项目A", Folders = new List<string> { "财务" } },
            new TenantProjectScope { Project = "项目A", Folders = new List<string>() }
        });
        var whole = Assert.Single(_registry.GrantsFor(_tenant.Id, "u_member"));
        Assert.Equal("项目A", whole.Project);
        Assert.Empty(whole.Folders);

        // Persisted through the tenant repository: a fresh registry sees the same scopes.
        var reloaded = new TenantRegistry(_root);
        var persisted = Assert.Single(reloaded.GrantsFor(_tenant.Id, "u_member"));
        Assert.Equal("项目A", persisted.Project);
        Assert.Empty(persisted.Folders);

        // An empty list removes the restriction.
        Assert.True(_registry.SetGrants(_tenant.Id, "u_member", Array.Empty<TenantProjectScope>()));
        Assert.Empty(_registry.GrantsFor(_tenant.Id, "u_member"));
        Assert.Empty(new TenantRegistry(_root).GrantsFor(_tenant.Id, "u_member"));
    }

    [Fact]
    public void SetMemberRole_ToOwner_DropsGrants_And_RemoveMember_DropsGrants()
    {
        _registry.SetGrants(_tenant.Id, "u_member", new[] { new TenantProjectScope { Project = "项目A" } });
        Assert.True(_registry.AddMember(_tenant.Id, "u_temp", TenantRoles.Member));
        _registry.SetGrants(_tenant.Id, "u_temp", new[] { new TenantProjectScope { Project = "项目A" } });

        _registry.SetMemberRole(_tenant.Id, "u_member", TenantRoles.Owner);
        Assert.Empty(_registry.GrantsFor(_tenant.Id, "u_member"));

        _registry.RemoveMember(_tenant.Id, "u_temp");
        Assert.Empty(_registry.GrantsFor(_tenant.Id, "u_temp"));
    }

    // ---------------------------------------------------------------- authorization

    [Fact]
    public void Member_Without_Grants_Keeps_Full_Access()
    {
        var auth = Authorize("u_member", TenantRoles.Member);
        Assert.False(auth.HasProjectRestrictions);
        Assert.True(auth.CanAccessProject("任意项目"));
        Assert.True(auth.CanAccess("任意项目", "任意文件夹"));
        Assert.Null(auth.GuardAccess("任意项目", "任意文件夹"));
        Assert.Null(auth.GuardWrite(new MetricDefinition { Project = "项目B", Folder = "其他" }, "项目A", "财务"));
    }

    [Fact]
    public void WholeProject_Grant_Allows_Every_Folder_Of_That_Project()
    {
        _registry.SetGrants(_tenant.Id, "u_member", new[]
        {
            new TenantProjectScope { Project = "项目A", Folders = new List<string>() }
        });
        var auth = Authorize("u_member", TenantRoles.Member);

        Assert.True(auth.HasProjectRestrictions);
        Assert.True(auth.CanAccessProject("项目A"));
        Assert.True(auth.CanAccess("项目A", null));
        Assert.True(auth.CanAccess("项目A", "财务"));
        Assert.False(auth.CanAccessProject("项目B"));
        Assert.False(auth.CanAccess("项目B", null));
        Assert.NotNull(auth.GuardAccess("项目B", null));
        Assert.NotNull(auth.GuardDefinition(new DashboardDefinition { Project = "项目B" }));
        Assert.Null(auth.GuardDefinition(new DashboardDefinition { Project = "项目A", Folder = "任意" }));

        var filtered = auth.Filter(new IDefinition[]
        {
            new MetricDefinition { Id = "m1", Project = "项目A", Folder = "财务" },
            new MetricDefinition { Id = "m2", Project = "项目B" }
        }).Select(item => item.Id).ToList();
        Assert.Equal(new[] { "m1" }, filtered);
    }

    [Fact]
    public void FolderGrant_Limits_Access_To_The_Listed_Folders()
    {
        _registry.SetGrants(_tenant.Id, "u_member", new[]
        {
            new TenantProjectScope { Project = "项目A", Folders = new List<string> { " 财务 " } }
        });
        var auth = Authorize("u_member", TenantRoles.Member);

        Assert.True(auth.CanAccess("项目A", "财务"));
        Assert.False(auth.CanAccess("项目A", "其他"));
        Assert.False(auth.CanAccess("项目A", null));
        Assert.False(auth.CanAccess("项目B", "财务"));

        // Cannot overwrite or move a definition that lives outside the granted folder,
        // and cannot move one into a folder outside the scope either.
        Assert.NotNull(auth.GuardWrite(new MetricDefinition { Project = "项目A", Folder = "其他" }, "项目A", "财务"));
        Assert.NotNull(auth.GuardWrite(new MetricDefinition { Project = "项目A", Folder = "财务" }, "项目A", "其他"));
        Assert.NotNull(auth.GuardWrite(null, "项目A", null));
        Assert.Null(auth.GuardWrite(new MetricDefinition { Project = "项目A", Folder = "财务" }, "项目A", "财务"));
    }

    [Fact]
    public void Owner_PlatformAdmin_And_System_Ignore_Grants()
    {
        _registry.SetGrants(_tenant.Id, "u_owner", new[] { new TenantProjectScope { Project = "项目A" } });
        var owner = Authorize("u_owner", TenantRoles.Owner);
        Assert.True(owner.CanManageTenant);
        Assert.True(owner.CanManageDatasources);
        Assert.False(owner.HasProjectRestrictions);
        Assert.True(owner.CanAccess("项目B", "任意"));

        var adminHttp = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "u_admin"),
                new Claim(ClaimTypes.Role, "PlatformAdmin")
            }, "test"))
        };
        var admin = Authorize("u_admin", TenantRoles.Member, adminHttp);
        Assert.True(admin.CanManageTenant);
        Assert.False(admin.HasProjectRestrictions);
        Assert.True(admin.CanAccess("项目B", "任意"));

        // An API key / background identity carries no row-security role.
        var system = Authorize(null, null);
        Assert.True(system.IsSystem);
        Assert.True(system.CanManageTenant);
        Assert.True(system.CanManageDatasources);
        Assert.False(system.HasProjectRestrictions);
        Assert.True(system.CanAccess("项目B", "任意"));
    }

    [Fact]
    public void Restricted_Role_Never_Manages_Datasources()
    {
        _registry.AddRole(_tenant.Id, "华东区");
        _registry.SetMemberRole(_tenant.Id, "u_member", "华东区");
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [TenantDataAccess.MembersCanManageSetting] = "true"
            })
            .Build();
        var auth = Authorize("u_member", "华东区", config: config);

        Assert.True(auth.IsRestricted);
        Assert.False(auth.CanManageTenant);
        Assert.False(auth.CanManageDatasources);
        Assert.False(auth.CanSeeCredentials);
    }

    private TenantAuthorization Authorize(string? userId, string? role, DefaultHttpContext? http = null,
        IConfiguration? config = null)
    {
        var context = new TenantContext(_registry);
        context.Bind(_tenant);
        return new TenantAuthorization(
            new HttpContextAccessor { HttpContext = http ?? new DefaultHttpContext() },
            new RowSecurityContext { UserId = userId, Role = role },
            config ?? new ConfigurationBuilder().Build(),
            _registry,
            context);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* temp files may still be mapped */ }
    }
}
