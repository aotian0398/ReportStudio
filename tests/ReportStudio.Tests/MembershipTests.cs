using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

public class MembershipTests
{
    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Creating_a_tenant_can_assign_an_owner()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            var (tenant, _) = registry.Create("客户 A", seedSamples: false, ownerUserId: "u_1");

            Assert.Equal(TenantRoles.Owner, registry.RoleOf(tenant.Id, "u_1"));
            Assert.Single(registry.TenantsForUser("u_1"));
            Assert.Equal(1, registry.OwnerCount(tenant.Id));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Members_can_be_added_promoted_and_removed()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            var (tenant, _) = registry.Create("客户 A", seedSamples: false, ownerUserId: "u_owner");
            Assert.True(registry.AddMember(tenant.Id, "u_member"));
            Assert.False(registry.AddMember(tenant.Id, "u_member"));

            Assert.Equal(TenantRoles.Member, registry.RoleOf(tenant.Id, "u_member"));
            Assert.Single(registry.TenantsForUser("u_member"));

            registry.SetMemberRole(tenant.Id, "u_member", TenantRoles.Owner);
            Assert.Equal(2, registry.OwnerCount(tenant.Id));

            Assert.True(registry.RemoveMember(tenant.Id, "u_member"));
            Assert.Null(registry.RoleOf(tenant.Id, "u_member"));
            Assert.Empty(registry.TenantsForUser("u_member"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Disabled_tenant_disappears_from_the_user_switcher()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            var (tenant, _) = registry.Create("客户 A", seedSamples: false, ownerUserId: "u_1");

            registry.SetDisabled(tenant.Id, true);

            Assert.Empty(registry.TenantsForUser("u_1"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Tenant_admins_can_create_assign_and_remove_custom_roles()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            var (tenant, _) = registry.Create("客户 A", seedSamples: false, ownerUserId: "u_owner");

            var (role, error) = registry.AddRole(tenant.Id, "  华东区  ");
            Assert.Null(error);
            Assert.Equal("华东区", role!.Name);
            Assert.NotNull(registry.AddRole(tenant.Id, "华东区").Error);
            Assert.NotNull(registry.AddRole(tenant.Id, "owner").Error);
            Assert.NotNull(registry.AddRole(tenant.Id, "  ").Error);
            Assert.Null(registry.AddRole(tenant.Id, "Sales").Error);
            Assert.NotNull(registry.AddRole(tenant.Id, "sales").Error); // case-insensitive duplicate
            Assert.Equal("华东区", registry.ResolveRole(tenant.Id, "华东区"));
            Assert.Equal("Sales", registry.ResolveRole(tenant.Id, "SALES"));
            Assert.Null(registry.ResolveRole(tenant.Id, "不存在"));

            Assert.True(registry.AddMember(tenant.Id, "u_a", "华东区"));
            Assert.Equal("华东区", registry.RoleOf(tenant.Id, "u_a"));
            Assert.False(registry.AddMember(tenant.Id, "u_b", "不存在"));
            Assert.Null(registry.RoleOf(tenant.Id, "u_b"));

            var inUse = registry.RemoveRole(tenant.Id, "华东区");
            Assert.False(inUse.Removed);
            Assert.Contains("成员", inUse.Error);
            Assert.False(registry.SetMemberRole(tenant.Id, "u_a", "不存在"));
            Assert.Equal("华东区", registry.RoleOf(tenant.Id, "u_a"));

            Assert.True(registry.SetMemberRole(tenant.Id, "u_a", TenantRoles.Member));
            var removed = registry.RemoveRole(tenant.Id, "华东区");
            Assert.True(removed.Removed);
            Assert.Null(removed.Error);
            Assert.DoesNotContain(registry.CustomRolesFor(tenant.Id), item => item.Name == "华东区");

            // Built-in roles can never be deleted.
            Assert.False(registry.RemoveRole(tenant.Id, TenantRoles.Owner).Removed);
            Assert.False(registry.RemoveRole(tenant.Id, TenantRoles.Member).Removed);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Custom_roles_and_assignments_persist_with_the_tenant()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            var (tenant, _) = registry.Create("客户 A", seedSamples: false, ownerUserId: "u_owner");
            registry.AddRole(tenant.Id, "华东区");
            Assert.True(registry.AddMember(tenant.Id, "u_a", "华东区"));

            var reloaded = new TenantRegistry(root);
            Assert.Equal("华东区", Assert.Single(reloaded.CustomRolesFor(tenant.Id)).Name);
            Assert.Equal("华东区", reloaded.RoleOf(tenant.Id, "u_a"));
            Assert.True(reloaded.SetMemberRole(tenant.Id, "u_a", "Member"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Legacy_users_get_memberships_for_their_default_tenant()
    {
        var root = NewRoot();
        try
        {
            var registry = new TenantRegistry(root);
            var (tenant, _) = registry.Create("客户 A", seedSamples: false);
            var users = new[]
            {
                new PlatformUser { Id = "u_1", Email = "a@example.com", DefaultTenantId = tenant.Id, Role = "User" },
                new PlatformUser { Id = "u_2", Email = "b@example.com", DefaultTenantId = tenant.Id, Role = "User" }
            };

            var added = registry.EnsureMemberships(users);

            Assert.Equal(2, added);
            Assert.Equal(TenantRoles.Owner, registry.RoleOf(tenant.Id, "u_1"));
            Assert.Equal(TenantRoles.Member, registry.RoleOf(tenant.Id, "u_2"));
            Assert.Equal(0, registry.EnsureMemberships(users)); // idempotent
        }
        finally { Directory.Delete(root, true); }
    }
}
