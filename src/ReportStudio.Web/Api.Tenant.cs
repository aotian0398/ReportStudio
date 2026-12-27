using System.Security.Claims;
using ReportStudio.Models;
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

public sealed class CreateRoleRequest
{
    public string? Name { get; set; }
}

public sealed class RenameTenantRequest
{
    public string? Name { get; set; }
}

public sealed class ProjectGrantScopeRequest
{
    public string? Project { get; set; }
    public List<string>? Folders { get; set; }
}

public sealed class MemberGrantsRequest
{
    public List<ProjectGrantScopeRequest>? Scopes { get; set; }
}

/// <summary>Current tenant profile and membership management (owner-only for writes).</summary>
public static class TenantApi
{
    public static void MapTenantApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/tenant");

        api.MapGet("", (TenantContext context, TenantRegistry tenants, PlatformUserStore users, HttpContext http, TenantAuthorization auth) =>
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
                canManage = auth.CanManageTenant,
                seats = members.Count,
                members
            });
        });

        // ------------------------------------------------ tenant-defined RLS roles

        // Every member may read the role list (the datasource editor shows it); only tenant
        // administrators may create or delete roles.
        api.MapGet("/roles", (TenantContext context, TenantRegistry tenants, HttpContext http, TenantAuthorization auth) =>
        {
            var (_, _, error) = Current(context, tenants, http);
            if (error is not null) return error;
            return Results.Ok(RoleViews(context.Tenant!));
        });

        api.MapPost("/roles", (CreateRoleRequest request, TenantContext context, TenantRegistry tenants,
            HttpContext http, TenantAuthorization auth) =>
        {
            var (_, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!auth.CanManageTenant)
                return Results.Json(new { error = "只有租户所有者可以创建角色" }, statusCode: 403);

            var (role, roleError) = tenants.AddRole(context.Tenant!.Id, request.Name);
            if (roleError is not null) return Results.BadRequest(new { error = roleError });
            context.Store.RecordAudit("role.create", role!.Name, role.Name, context.Tenant.Id);
            return Results.Ok(new { name = role!.Name, builtIn = false, createdAt = role.CreatedAt });
        });

        api.MapDelete("/roles/{name}", (string name, TenantContext context, TenantRegistry tenants,
            HttpContext http, TenantAuthorization auth) =>
        {
            var (_, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!auth.CanManageTenant)
                return Results.Json(new { error = "只有租户所有者可以删除角色" }, statusCode: 403);

            var tenant = context.Tenant!;
            var canonical = tenants.ResolveRole(tenant.Id, name);
            if (canonical is null) return Results.NotFound(new { error = "角色不存在" });
            if (TenantRoles.IsBuiltIn(canonical))
                return Results.BadRequest(new { error = "内置角色不能删除" });

            var usedByRules = context.Store.DataSources.Any(source =>
                (source.RowSecurity ?? new List<RowSecurityRule>()).Any(rule =>
                    (rule.Roles ?? new List<string>()).Any(role =>
                        string.Equals((role ?? "").Trim(), canonical, StringComparison.OrdinalIgnoreCase))));
            if (usedByRules)
                return Results.BadRequest(new { error = "该角色正在被数据源的行级安全规则使用，请先移除相关规则" });

            var (removed, roleError) = tenants.RemoveRole(tenant.Id, canonical);
            if (!removed) return Results.BadRequest(new { error = roleError });
            context.Store.RecordAudit("role.delete", canonical, canonical, tenant.Id);
            return Results.Ok(new { removed = true });
        });

        // ------------------------------------------------ project / folder scopes

        api.MapGet("/grants", (TenantContext context, TenantRegistry tenants, HttpContext http, TenantAuthorization auth) =>
        {
            var (_, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!auth.CanManageTenant)
                return Results.Json(new { error = "只有租户所有者可以查看项目权限" }, statusCode: 403);

            return Results.Ok((context.Tenant!.ProjectGrants ?? new List<TenantProjectGrant>()).Select(grant => new
            {
                grant.UserId,
                scopes = grant.Scopes.Select(scope => new { scope.Project, scope.Folders })
            }));
        });

        api.MapPut("/members/{userId}/grants", (string userId, MemberGrantsRequest request, TenantContext context,
            TenantRegistry tenants, PlatformUserStore users, HttpContext http, TenantAuthorization auth) =>
        {
            var (_, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!auth.CanManageTenant)
                return Results.Json(new { error = "只有租户所有者可以设置项目权限" }, statusCode: 403);

            var tenant = context.Tenant!;
            var member = tenants.MemberOf(tenant.Id, userId);
            if (member is null) return Results.NotFound(new { error = "该用户不是租户成员" });
            if (string.Equals(member.Role, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "所有者始终可以访问所有项目，无需设置项目权限" });

            var scopes = (request.Scopes ?? new List<ProjectGrantScopeRequest>())
                .Select(scope => new TenantProjectScope
                {
                    Project = scope.Project ?? "",
                    Folders = (scope.Folders ?? new List<string>())
                        .Select(folder => ReportStudio.Storage.ReportStore.NormalizeFolder(folder) ?? "")
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList()
                })
                .Where(scope => (scope.Project ?? "").Trim().Length > 0)
                .Select(scope => new TenantProjectScope
                {
                    Project = ReportStudio.Models.ProjectDefaults.Normalize(scope.Project),
                    Folders = scope.Folders
                })
                .GroupBy(scope => scope.Project, StringComparer.OrdinalIgnoreCase)
                .Select(group => new TenantProjectScope
                {
                    Project = group.First().Project,
                    Folders = group.SelectMany(scope => scope.Folders)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                })
                .ToList();

            tenants.SetGrants(tenant.Id, userId, scopes);
            context.Store.RecordAudit("member.grants", userId, users.FindById(userId)?.Email, tenant.Id,
                changes: new[]
                {
                    new ReportStudio.Storage.Persistence.AuditChange(
                        "projectGrants", null,
                        scopes.Count == 0
                            ? "（全部项目）"
                            : string.Join(", ", scopes.Select(scope => scope.Folders.Count == 0
                                ? scope.Project
                                : scope.Project + ":" + string.Join("/", scope.Folders))))
                });
            return Results.Ok(new
            {
                userId,
                scopes = scopes.Select(scope => new { scope.Project, scope.Folders })
            });
        });

        api.MapPost("/rename", (RenameTenantRequest request, TenantContext context, TenantRegistry tenants,
            HttpContext http, TenantAuthorization auth) =>
        {
            var (_, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!auth.CanManageTenant)
                return Results.Json(new { error = "只有租户所有者可以修改名称" }, statusCode: 403);
            if (string.IsNullOrWhiteSpace(request.Name)) return Results.BadRequest(new { error = "请填写租户名称" });

            var previousName = context.Tenant!.Name;
            tenants.Rename(context.Tenant!.Id, request.Name.Trim());
            context.Store.RecordAudit("tenant.rename", context.Tenant.Id, context.Tenant.Name, context.Tenant.Id,
                changes: new[] { new ReportStudio.Storage.Persistence.AuditChange("name", previousName, context.Tenant.Name) });
            return Results.Ok(new { name = context.Tenant!.Name });
        });

        api.MapPost("/members", (AddMemberRequest request, TenantContext context, TenantRegistry tenants,
            PlatformUserStore users, HttpContext http, TenantAuthorization auth) =>
        {
            var (_, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!auth.CanManageTenant)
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
            var role = string.IsNullOrWhiteSpace(request.Role)
                ? TenantRoles.Member
                : tenants.ResolveRole(tenant.Id, request.Role);
            if (role is null) return Results.BadRequest(new { error = $"角色不存在：{request.Role}" });

            if (!tenants.AddMember(tenant.Id, user.Id, role))
                return Results.BadRequest(new { error = "该用户已经是租户成员" });

            context.Store.RecordAudit("member.add", user.Id, user.Email, tenant.Id,
                changes: new[] { new ReportStudio.Storage.Persistence.AuditChange("role", null, role) });
            return Results.Ok(new
            {
                userId = user.Id,
                email = user.Email,
                role,
                note = "对方登录后可在顶部切换到该租户"
            });
        });

        api.MapPost("/members/{userId}/role", (string userId, MemberRoleRequest request, TenantContext context,
            TenantRegistry tenants, PlatformUserStore users, HttpContext http, TenantAuthorization auth) =>
        {
            var (_, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!auth.CanManageTenant)
                return Results.Json(new { error = "只有租户所有者可以修改角色" }, statusCode: 403);

            var tenant = context.Tenant!;
            var member = tenants.MemberOf(tenant.Id, userId);
            if (member is null) return Results.NotFound(new { error = "该用户不是租户成员" });

            var role = string.IsNullOrWhiteSpace(request.Role)
                ? TenantRoles.Member
                : tenants.ResolveRole(tenant.Id, request.Role);
            if (role is null) return Results.BadRequest(new { error = $"角色不存在：{request.Role}" });

            var wasOwner = string.Equals(member.Role, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase);
            var staysOwner = string.Equals(role, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase);
            if (wasOwner && !staysOwner && tenants.OwnerCount(tenant.Id) <= 1)
                return Results.BadRequest(new { error = "至少保留一个所有者" });

            var previousRole = member.Role;
            tenants.SetMemberRole(tenant.Id, userId, role);
            context.Store.RecordAudit("member.role", userId, users.FindById(userId)?.Email, tenant.Id,
                changes: new[] { new ReportStudio.Storage.Persistence.AuditChange("role", previousRole, role) });
            return Results.Ok(new { userId, email = users.FindById(userId)?.Email, role });
        });

        api.MapDelete("/members/{userId}", (string userId, TenantContext context, TenantRegistry tenants,
            PlatformUserStore users, HttpContext http, TenantAuthorization auth) =>
        {
            var (currentUserId, tenantRole, error) = Current(context, tenants, http);
            if (error is not null) return error;
            if (!auth.CanManageTenant)
                return Results.Json(new { error = "只有租户所有者可以移除成员" }, statusCode: 403);

            var tenant = context.Tenant!;
            var member = tenants.MemberOf(tenant.Id, userId);
            if (member is null) return Results.NotFound(new { error = "该用户不是租户成员" });
            if (string.Equals(member.Role, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase) &&
                tenants.OwnerCount(tenant.Id) <= 1)
                return Results.BadRequest(new { error = "至少保留一个所有者" });

            var removedRole = member.Role;
            tenants.RemoveMember(tenant.Id, userId);
            context.Store.RecordAudit("member.remove", userId, users.FindById(userId)?.Email, tenant.Id,
                changes: new[] { new ReportStudio.Storage.Persistence.AuditChange("role", removedRole, null) });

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

    private static object[] RoleViews(Tenant tenant)
    {
        var roles = new List<object>
        {
            new { name = TenantRoles.Owner, builtIn = true, createdAt = (DateTime?)null },
            new { name = TenantRoles.Member, builtIn = true, createdAt = (DateTime?)null }
        };
        foreach (var role in tenant.CustomRoles ?? new List<TenantRoleDefinition>())
            roles.Add(new { name = role.Name, builtIn = false, createdAt = (DateTime?)role.CreatedAt });
        return roles.ToArray();
    }
}
