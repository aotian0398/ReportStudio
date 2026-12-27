using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using ReportStudio.Tenancy;

namespace ReportStudio;

public static class AuthEndpoints
{
    public sealed class RegisterRequest
    {
        public string? Email { get; set; }
        public string? Password { get; set; }
    }

    public sealed class LoginRequest
    {
        public string? Email { get; set; }
        public string? Password { get; set; }
    }

    public sealed class SwitchTenantRequest
    {
        public string? TenantId { get; set; }
    }

    public static void MapAuthApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/auth");

        api.MapPost("/register", async (RegisterRequest req, PlatformUserStore users, TenantRegistry tenants,
            IConfiguration configuration, HttpContext ctx) =>
        {
            var email = (req.Email ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
                return Results.BadRequest(new { error = "请输入有效的邮箱" });
            if (string.IsNullOrWhiteSpace(req.Password) || req.Password.Length < 6)
                return Results.BadRequest(new { error = "密码至少 6 位" });

            try
            {
                var isFirstUser = !users.HasAnyUser();
                var role = isFirstUser ? "PlatformAdmin" : "User";
                var selfSignup = configuration.GetValue("Tenancy:SelfSignupCreatesTenant", true);
                var seedNew = configuration.GetValue("Tenancy:SeedNewTenants", false);

                var (user, _) = users.Create(email, req.Password, role, null);
                Tenant? tenant;

                if (isFirstUser)
                {
                    // The platform administrator lives in the seeded default workspace.
                    tenant = tenants.Find(TenantRegistry.DefaultTenantId)
                             ?? tenants.Tenants.FirstOrDefault(t => !t.Disabled);
                    if (tenant is null)
                    {
                        var created = tenants.Create("示例租户", seedNew);
                        tenant = created.Tenant;
                    }
                    tenants.AddMember(tenant.Id, user.Id, TenantRoles.Owner);
                }
                else if (selfSignup)
                {
                    // SaaS self-service: every registration gets its own isolated workspace.
                    var created = tenants.Create(TenantNameFor(email), seedNew, user.Id, TenantRoles.Owner);
                    tenant = created.Tenant;
                }
                else
                {
                    // Invite-only style: join the first active workspace as a member.
                    tenant = tenants.Tenants.FirstOrDefault(t => !t.Disabled);
                    if (tenant is null)
                        return Results.BadRequest(new { error = "系统未配置可用租户，请联系平台管理员" });
                    tenants.AddMember(tenant.Id, user.Id, TenantRoles.Member);
                }

                users.SetDefaultTenant(user.Id, tenant?.Id);
                user.DefaultTenantId = tenant?.Id;

                await SignInUserAsync(ctx, user);
                return Results.Ok(new
                {
                    id = user.Id,
                    email = user.Email,
                    role = user.Role,
                    tenantId = tenant?.Id,
                    tenantName = tenant?.Name
                });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPost("/login", async (LoginRequest req, PlatformUserStore users, TenantRegistry tenants, HttpContext ctx) =>
        {
            var email = (req.Email ?? "").Trim().ToLowerInvariant();
            var user = users.FindByEmail(email);
            if (user is null || user.IsDisabled || !users.ValidatePassword(user, req.Password ?? ""))
                return Results.Json(new { error = "邮箱或密码不正确" }, statusCode: StatusCodes.Status401Unauthorized);

            // Pick an accessible workspace; a removed user must not keep a stale tenant claim.
            var memberships = tenants.TenantsForUser(user.Id);
            if (memberships.Count == 0)
                return Results.Json(new { error = "该账号未加入任何租户，请联系租户所有者邀请你" },
                    statusCode: StatusCodes.Status403Forbidden);

            var active = memberships.FirstOrDefault(t => string.Equals(t.Id, user.DefaultTenantId, StringComparison.OrdinalIgnoreCase))
                         ?? memberships[0];
            if (!string.Equals(active.Id, user.DefaultTenantId, StringComparison.OrdinalIgnoreCase))
            {
                users.SetDefaultTenant(user.Id, active.Id);
                user.DefaultTenantId = active.Id;
            }

            await SignInUserAsync(ctx, user);
            return Results.Ok(new
            {
                id = user.Id,
                email = user.Email,
                role = user.Role,
                defaultTenantId = user.DefaultTenantId,
                tenantName = active.Name
            });
        });

        api.MapPost("/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Ok(new { ok = true });
        });

        api.MapGet("/me", async (HttpContext ctx, TenantRegistry tenants, PlatformUserStore users,
            IConfiguration configuration) =>
        {
            if (ctx.User?.Identity?.IsAuthenticated != true)
                return Results.Ok(new { authenticated = false });

            var email = ctx.User.FindFirst(ClaimTypes.Email)?.Value ?? ctx.User.FindFirst(ClaimTypes.Name)?.Value;
            var role = ctx.User.FindFirst(ClaimTypes.Role)?.Value;
            var userId = ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "";
            var memberships = tenants.TenantsForUser(userId);
            var claimedId = ctx.User.FindFirst("tenant_id")?.Value;
            var active = memberships.FirstOrDefault(t => string.Equals(t.Id, claimedId, StringComparison.OrdinalIgnoreCase))
                         ?? memberships.FirstOrDefault();

            // A removed/disabled tenant leaves a stale claim in the cookie; move to a valid membership.
            if (active is not null && !string.Equals(active.Id, claimedId, StringComparison.OrdinalIgnoreCase))
            {
                var user = users.FindById(userId);
                if (user is not null)
                {
                    users.SetDefaultTenant(user.Id, active.Id);
                    user.DefaultTenantId = active.Id;
                    await SignInUserAsync(ctx, user);
                }
            }

            var tenantRole = active is null ? null : tenants.RoleOf(active.Id, userId);
            var manageTenant = TenantAccess.IsPlatformAdmin(ctx) ||
                               string.Equals(tenantRole, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase);
            var manageDatasources = manageTenant ||
                                    (string.Equals(tenantRole, TenantRoles.Member, StringComparison.OrdinalIgnoreCase) &&
                                     configuration.GetValue(TenantDataAccess.MembersCanManageSetting, false));
            var grants = active is null || manageTenant
                ? new List<TenantProjectScope>()
                : tenants.GrantsFor(active.Id, userId).ToList();

            return Results.Ok(new
            {
                authenticated = true,
                email,
                role,
                defaultTenantId = active?.Id,
                capabilities = new { manageTenant, manageDatasources },
                projectRestricted = grants.Count > 0,
                scopes = grants.Select(scope => new { scope.Project, scope.Folders }),
                tenant = active is null ? null : new
                {
                    id = active.Id,
                    name = active.Name,
                    role = tenantRole
                },
                tenants = memberships.Select(t => new
                {
                    id = t.Id,
                    name = t.Name,
                    role = tenants.RoleOf(t.Id, userId)
                })
            });
        });

        api.MapPost("/switch-tenant", async (SwitchTenantRequest request, PlatformUserStore users,
            TenantRegistry tenants, HttpContext ctx) =>
        {
            var userId = ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var user = string.IsNullOrWhiteSpace(userId) ? null : users.FindById(userId);
            if (user is null || user.IsDisabled)
                return Results.Json(new { error = "登录状态已失效" }, statusCode: StatusCodes.Status401Unauthorized);

            var tenant = tenants.TenantsForUser(user.Id).FirstOrDefault(t =>
                string.Equals(t.Id, request.TenantId, StringComparison.OrdinalIgnoreCase));
            if (tenant is null)
                return Results.BadRequest(new { error = "你不在该租户中，无法切换" });

            users.SetDefaultTenant(user.Id, tenant.Id);
            user.DefaultTenantId = tenant.Id;
            await SignInUserAsync(ctx, user);
            return Results.Ok(new
            {
                id = tenant.Id,
                name = tenant.Name,
                role = tenants.RoleOf(tenant.Id, user.Id)
            });
        });
    }

    /// <summary>Tenant display name from the registration email (public mailboxes use the local part).</summary>
    private static string TenantNameFor(string email)
    {
        var at = email.LastIndexOf('@');
        var domain = at >= 0 ? email[(at + 1)..] : "";
        var local = at > 0 ? email[..at] : email;
        var publicDomains = new[]
        {
            "gmail.com", "outlook.com", "hotmail.com", "live.com", "qq.com", "163.com",
            "126.com", "sina.com", "icloud.com", "yahoo.com", "foxmail.com"
        };
        if (string.IsNullOrWhiteSpace(domain) || publicDomains.Contains(domain, StringComparer.OrdinalIgnoreCase))
            return $"{local} 的工作区";
        return domain;
    }

    private static async Task SignInUserAsync(HttpContext ctx, PlatformUser user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.Email),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Role, user.Role),
        };
        if (!string.IsNullOrWhiteSpace(user.DefaultTenantId))
            claims.Add(new Claim("tenant_id", user.DefaultTenantId));

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    }
}
