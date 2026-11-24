using System.Security.Claims;
using ReportStudio.Tenancy;

namespace ReportStudio;

public sealed class AddMemberRequest
{
    public string? Email { get; set; }
    public string? Role { get; set; }
}

public sealed class MemberRoleRequest
{
    public string? Role { get; set; }
}

public sealed class RenameTenantRequest
{
    public string? Name { get; set; }
}

/// <summary>Current tenant profile and membership management (owner-only for writes).</summary>
public static class TenantApi
{
    public static void MapTenantApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/tenant");

        api.MapGet("", (TenantContext context, TenantRegistry tenants, PlatformUserStore users, HttpContext http) =>
        {
            var (userId, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            var tenant = context.Tenant!;

            var members = tenant.Members
                .Select(member =>
                {
                    var user = users.FindById(member.UserId);
                    return new
                    {
                        userId = member.UserId,
                        email = user?.Email ?? "（账号已删除）",
                        role = member.Role,
                        createdAt = member.CreatedAt,
                        isSelf = member.UserId == userId
                    };
                })
                .OrderByDescending(m => string.Equals(m.role, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase))
                .ThenBy(m => m.email, StringComparer.CurrentCulture)
                .ToList();

            return Results.Ok(new
            {
                id = tenant.Id,
                name = tenant.Name,
                createdAt = tenant.CreatedAt,
                role = tenantRole,
                canManage = CanManage(http, tenantRole),
                seats = members.Count,
                members
            });
        });

        api.MapPost("/rename", (RenameTenantRequest request, TenantContext context, TenantRegistry tenants,
            HttpContext http) =>
        {
            var (_, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!CanManage(http, tenantRole))
                return Results.Json(new { error = "只有租户所有者可以修改名称" }, statusCode: 403);
            if (string.IsNullOrWhiteSpace(request.Name)) return Results.BadRequest(new { error = "请填写租户名称" });

            tenants.Rename(context.Tenant!.Id, request.Name.Trim());
            return Results.Ok(new { name = context.Tenant!.Name });
        });

        api.MapPost("/members", (AddMemberRequest request, TenantContext context, TenantRegistry tenants,
            PlatformUserStore users, HttpContext http) =>
        {
            var (_, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!CanManage(http, tenantRole))
                return Results.Json(new { error = "只有租户所有者可以邀请成员" }, statusCode: 403);

            var email = (request.Email ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
                return Results.BadRequest(new { error = "请输入有效的邮箱" });

            var user = users.FindByEmail(email);
            if (user is null)
                return Results.NotFound(new { error = "该邮箱还没有注册账号，请让对方先注册后再邀请" });
            if (user.IsDisabled)
                return Results.BadRequest(new { error = "该账号已被禁用" });

            var tenant = context.Tenant!;
            if (!tenants.AddMember(tenant.Id, user.Id, request.Role))
                return Results.BadRequest(new { error = "该用户已经是租户成员" });

            return Results.Ok(new
            {
                userId = user.Id,
                email = user.Email,
                role = tenants.RoleOf(tenant.Id, user.Id),
                note = "对方登录后可在顶部切换到该租户"
            });
        });

        api.MapPost("/members/{userId}/role", (string userId, MemberRoleRequest request, TenantContext context,
            TenantRegistry tenants, PlatformUserStore users, HttpContext http) =>
        {
            var (_, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!CanManage(http, tenantRole))
                return Results.Json(new { error = "只有租户所有者可以修改角色" }, statusCode: 403);

            var tenant = context.Tenant!;
            var member = tenants.MemberOf(tenant.Id, userId);
            if (member is null) return Results.NotFound(new { error = "该用户不是租户成员" });

            var role = string.Equals(request.Role, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase)
                ? TenantRoles.Owner
                : TenantRoles.Member;
            if (string.Equals(member.Role, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase) &&
                role == TenantRoles.Member && tenants.OwnerCount(tenant.Id) <= 1)
                return Results.BadRequest(new { error = "至少保留一个所有者" });

            tenants.SetMemberRole(tenant.Id, userId, role);
            return Results.Ok(new { userId, email = users.FindById(userId)?.Email, role });
        });

        api.MapDelete("/members/{userId}", (string userId, TenantContext context, TenantRegistry tenants,
            PlatformUserStore users, HttpContext http) =>
        {
            var (currentUserId, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!CanManage(http, tenantRole))
                return Results.Json(new { error = "只有租户所有者可以移除成员" }, statusCode: 403);

            var tenant = context.Tenant!;
            var member = tenants.MemberOf(tenant.Id, userId);
            if (member is null) return Results.NotFound(new { error = "该用户不是租户成员" });
            if (string.Equals(member.Role, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase) &&
                tenants.OwnerCount(tenant.Id) <= 1)
                return Results.BadRequest(new { error = "至少保留一个所有者" });

            tenants.RemoveMember(tenant.Id, userId);

            // If the removed user was working in this tenant, move them to another workspace.
            var target = users.FindById(userId);
            if (target is not null && string.Equals(target.DefaultTenantId, tenant.Id, StringComparison.OrdinalIgnoreCase))
                users.SetDefaultTenant(userId, tenants.TenantsForUser(userId).FirstOrDefault()?.Id);

            return Results.Ok(new { removed = true, self = userId == currentUserId });
        });
    }

    private static (string UserId, string? TenantRole, IResult? Error) Current(TenantContext context,
        TenantRegistry tenants, HttpContext http)
    {
        var userId = http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(userId))
            return ("", null, Results.Json(new { error = "登录状态已失效" }, statusCode: 401));
        var tenant = context.Tenant;
        if (tenant is null) return (userId, null, Results.Json(new { error = "未绑定租户" }, statusCode: 401));
        return (userId, tenants.RoleOf(tenant.Id, userId), null);
    }

    private static bool CanManage(HttpContext http, string? tenantRole) =>
        string.Equals(http.User.FindFirst(ClaimTypes.Role)?.Value, "PlatformAdmin", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(tenantRole, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase);
}
