using System.Security.Claims;
using ReportStudio.Tenancy;

namespace ReportStudio;

/// <summary>
/// Tenant-level administration: the tenant's Owner, or a platform administrator.
/// Row-security roles never grant these capabilities — they only select RLS rules.
/// </summary>
public static class TenantAccess
{
    public static bool IsPlatformAdmin(HttpContext http) =>
        string.Equals(http.User.FindFirst(ClaimTypes.Role)?.Value, "PlatformAdmin", StringComparison.OrdinalIgnoreCase);

    public static bool CanManage(HttpContext http, string? tenantRole) =>
        IsPlatformAdmin(http) ||
        string.Equals(tenantRole, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase);
}
