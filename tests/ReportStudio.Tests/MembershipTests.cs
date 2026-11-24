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
