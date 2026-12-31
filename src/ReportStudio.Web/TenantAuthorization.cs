using System.Security.Claims;
using ReportStudio.Models;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio;

/// <summary>
/// Single authorization entry point for tenant API endpoints. It folds together the caller's
/// system / owner / platform-admin capabilities (tenant administration, datasource management,
/// credential visibility) and the member's optional project / folder scopes from
/// <see cref="Tenant.ProjectGrants"/>. Endpoints ask this service instead of re-deriving rules
/// from claims, roles and configuration individually.
/// </summary>
public sealed class TenantAuthorization
{
    private readonly IHttpContextAccessor _accessor;
    private readonly RowSecurityContext _security;
    private readonly IConfiguration _config;
    private readonly TenantRegistry _tenants;
    private readonly TenantContext _context;
    private IReadOnlyList<TenantProjectScope>? _scopes;

    public TenantAuthorization(IHttpContextAccessor accessor, RowSecurityContext security, IConfiguration config,
        TenantRegistry tenants, TenantContext context)
    {
        _accessor = accessor;
        _security = security;
        _config = config;
        _tenants = tenants;
        _context = context;
    }

    private HttpContext? Http => _accessor.HttpContext;

    /// <summary>API-key / background identity: not a cookie user, row-security rules do not restrict it.</summary>
    public bool IsSystem => _security.IsSystem;

    public bool IsPlatformAdmin => Http is not null && TenantAccess.IsPlatformAdmin(Http);

    public string? UserId => !string.IsNullOrWhiteSpace(_security.UserId)
        ? _security.UserId
        : Http?.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

    public string? Role => _security.Role;

    public string? Actor => Http?.User.Identity?.Name ?? UserId;

    /// <summary>A tenant-defined row-security role (never grants functional capabilities).</summary>
    public bool IsRestricted => _security.IsRestricted;

    /// <summary>Owner / platform administrator / system identity: tenant administration and RLS edits.</summary>
    public bool CanManageTenant => IsSystem || (Http is not null && TenantAccess.CanManage(Http, Role));

    /// <summary>May see database credentials and edit RLS rules (same as <see cref="CanManageTenant"/>).</summary>
    public bool CanManageData => IsSystem || (Http is not null && TenantDataAccess.CanManage(Http, _security));

    /// <summary>May create / delete datasources, connections and uploads (optional member opt-in).</summary>
    public bool CanManageDatasources => Http is not null && TenantDataAccess.CanManageDatasources(Http, _security, _config);

    /// <summary>Whether the caller may read database credentials in responses.</summary>
    public bool CanSeeCredentials => CanManageDatasources;

    // ---------------------------------------------------------------- project / folder scopes

    private IReadOnlyList<TenantProjectScope> Scopes
    {
        get
        {
            if (_scopes is not null) return _scopes;
            if (CanManageTenant)
                return _scopes = Array.Empty<TenantProjectScope>();
            var tenantId = _context.Tenant?.Id;
            var userId = UserId;
            if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(userId))
                return _scopes = Array.Empty<TenantProjectScope>();
            return _scopes = _tenants.GrantsFor(tenantId, userId);
        }
    }

    /// <summary>True when this member has explicit project/folder scopes configured.</summary>
    public bool HasProjectRestrictions => Scopes.Count > 0;

    public bool CanAccessProject(string? project)
    {
        if (CanManageTenant) return true;
        var scopes = Scopes;
        if (scopes.Count == 0) return true;
        var normalized = ProjectDefaults.Normalize(project);
        return scopes.Any(scope =>
            string.Equals(ProjectDefaults.Normalize(scope.Project), normalized, StringComparison.OrdinalIgnoreCase));
    }

    public bool CanAccess(string? project, string? folder)
    {
        if (CanManageTenant) return true;
        var scopes = Scopes;
        if (scopes.Count == 0) return true;
        var normalizedProject = ProjectDefaults.Normalize(project);
        var normalizedFolder = ReportStore.NormalizeFolder(folder) ?? "";
        foreach (var scope in scopes)
        {
            if (!string.Equals(ProjectDefaults.Normalize(scope.Project), normalizedProject, StringComparison.OrdinalIgnoreCase))
                continue;
            if (scope.Folders is null || scope.Folders.Count == 0) return true;
            if (scope.Folders.Any(folder =>
                    string.Equals(ReportStore.NormalizeFolder(folder) ?? "", normalizedFolder, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    public bool CanAccess(IDefinition? definition) =>
        definition is null || CanAccess(definition.Project, definition.Folder);

    /// <summary>Definitions the caller may see: project/folder scopes plus row-security scope where relevant.</summary>
    public IEnumerable<T> Filter<T>(IEnumerable<T> items) where T : IDefinition =>
        items.Where(item => CanAccess(item.Project, item.Folder));

    public IResult Forbidden(string message) =>
        Results.Json(new { error = message }, statusCode: StatusCodes.Status403Forbidden);

    /// <summary>Returns a 403 result when the caller cannot access the target project/folder, else null.</summary>
    public IResult? GuardAccess(string? project, string? folder, string message = "无权访问该项目或文件夹的内容。") =>
        CanAccess(project, folder) ? null : Forbidden(message);

    /// <summary>
    /// Guard for creating or updating a definition: a restricted member may neither overwrite a
    /// definition that lives outside its scopes nor move one (by changing Project / Folder) out of
    /// the scopes it may access.
    /// </summary>
    public IResult? GuardWrite(IDefinition? existing, string? project, string? folder)
    {
        if (existing is not null && !CanAccess(existing.Project, existing.Folder))
            return Forbidden("无权修改该项目或文件夹的内容。");
        if (!CanAccess(project, folder))
            return Forbidden("无权在该项目或文件夹中保存内容。");
        return null;
    }

    /// <summary>Guards operations on an already stored definition (delete, preview, toggle, ...).</summary>
    public IResult? GuardDefinition(IDefinition? definition, string message = "无权访问该项目或文件夹的内容。") =>
        definition is null || CanAccess(definition.Project, definition.Folder) ? null : Forbidden(message);
}
