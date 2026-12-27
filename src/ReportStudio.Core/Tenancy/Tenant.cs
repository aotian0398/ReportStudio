using System.Text.Json.Serialization;

namespace ReportStudio.Tenancy;

public static class TenantRoles
{
    public const string Owner = "Owner";
    public const string Member = "Member";

    /// <summary>Owner / Member are built into every tenant; all other tenant roles are row-security roles.</summary>
    public static bool IsBuiltIn(string? role) =>
        string.Equals((role ?? "").Trim(), Owner, StringComparison.OrdinalIgnoreCase) ||
        string.Equals((role ?? "").Trim(), Member, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A tenant-defined role. It grants no functional permissions: the only thing it changes is which
/// row-level security rules apply to a member. Only a tenant Owner (or platform administrator)
/// can create roles and assign them to members.
/// </summary>
public sealed class TenantRoleDefinition
{
    public string Name { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>One platform user's membership in a tenant.</summary>
public sealed class TenantMember
{
    public string UserId { get; set; } = "";
    public string Role { get; set; } = TenantRoles.Member;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// One project / folder scope granted to a member. Empty <see cref="Folders"/> means the whole
/// project; a folder entry restricts access to definitions in that folder ("" = 未分类).
/// </summary>
public sealed class TenantProjectScope
{
    public string Project { get; set; } = "";
    public List<string> Folders { get; set; } = new();
}

/// <summary>
/// Project/folder-level access restriction for one member. A member with no grants at all keeps
/// full access to every project (backward compatible); once at least one scope is configured the
/// member only sees and edits definitions inside those project/folder scopes. Owners, platform
/// administrators and API-key system identities are never restricted.
/// </summary>
public sealed class TenantProjectGrant
{
    public string UserId { get; set; } = "";
    public List<TenantProjectScope> Scopes { get; set; } = new();
}

/// <summary>An isolated customer workspace with its own data directory and API key.</summary>
public sealed class Tenant
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string KeyHash { get; set; } = "";
    public string KeySalt { get; set; } = "";

    /// <summary>First characters of the key, shown in the admin API so keys can be told apart.</summary>
    public string KeyPrefix { get; set; } = "";

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public bool Disabled { get; set; }

    /// <summary>Render jobs kept for this tenant (0 = keep the default).</summary>
    public int? JobRetention { get; set; }

    /// <summary>Platform users with access to this tenant.</summary>
    public List<TenantMember> Members { get; set; } = new();

    /// <summary>Roles created by the tenant administrator, used only by row-level security.</summary>
    public List<TenantRoleDefinition> CustomRoles { get; set; } = new();

    /// <summary>Optional project / folder access restrictions per member.</summary>
    public List<TenantProjectGrant> ProjectGrants { get; set; } = new();

    /// <summary>Tenant-level notification subscriptions (email / WeCom / DingTalk / Feishu / webhook).</summary>
    public List<ReportStudio.Notifications.NotificationSubscription> NotificationSubscriptions { get; set; } = new();

    /// <summary>Share / embed tokens for dashboards (only hashes of raw tokens are stored).</summary>
    public List<ShareToken> ShareTokens { get; set; } = new();
}
