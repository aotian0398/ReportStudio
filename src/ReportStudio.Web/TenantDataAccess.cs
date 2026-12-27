using ReportStudio.Models;
using ReportStudio.Security;

namespace ReportStudio;

/// <summary>
/// Who may open new data-access surface (datasources, shared connections, data uploads) and who may
/// see database credentials.
/// <para>
/// Row-level security can only narrow the rows of a datasource that already exists. A caller that
/// could add a datasource on the same connection — or re-point an existing one — would read every
/// row, so creating, deleting and re-pointing datasources is reserved for the tenant owner. When a
/// non-owner saves an existing datasource, the fields that decide <em>where data comes from</em>
/// (type, connection, files, RLS rules) are restored from the stored definition.
/// </para>
/// </summary>
public static class TenantDataAccess
{
    /// <summary>
    /// Opt-in for the pre-hardening behaviour: built-in Members may manage datasources as well.
    /// Tenant-defined (row-security) roles never may, whatever this is set to.
    /// </summary>
    public const string MembersCanManageSetting = "Tenancy:MembersCanManageDatasources";

    /// <summary>Owner / platform administrator / system API key: may see credentials and edit RLS rules.</summary>
    public static bool CanManage(HttpContext http, RowSecurityContext security) =>
        security.IsSystem || TenantAccess.CanManage(http, security.Role);

    /// <summary>
    /// Whether the caller may create / delete datasources, change their connection or upload data files.
    /// </summary>
    public static bool CanManageDatasources(HttpContext http, RowSecurityContext security, IConfiguration config)
    {
        if (CanManage(http, security)) return true;
        if (security.IsRestricted) return false;
        return config.GetValue(MembersCanManageSetting, false);
    }

    /// <summary>
    /// Copies the fields a caller may not change back onto the incoming definition. Row-level
    /// security rules are always owner-only; the fields that decide where data comes from (type,
    /// connection, files) are restored unless the caller may manage datasources.
    /// </summary>
    public static void RestoreProtectedFields(DataSourceDefinition input, DataSourceDefinition stored,
        bool restoreConnection)
    {
        if (restoreConnection)
        {
            input.Type = stored.Type;
            input.ConnectionId = stored.ConnectionId;
            input.ConnectionString = stored.ConnectionString;
            input.FilePath = stored.FilePath;
            input.ExtraFiles = stored.ExtraFiles?.ToList() ?? new List<string>();
        }

        input.RowSecurity = stored.RowSecurity?
            .Select(rule => new RowSecurityRule
            {
                Name = rule.Name,
                Clause = rule.Clause,
                Roles = (rule.Roles ?? new List<string>()).ToList()
            })
            .ToList() ?? new List<RowSecurityRule>();
    }

    public static DataSourceDefinition Visible(DataSourceDefinition source, bool credentials) =>
        credentials ? source : source.WithoutCredentials();

    public static DatabaseConnection Visible(DatabaseConnection connection, bool credentials) =>
        credentials ? connection : connection.WithoutCredentials();

    public static List<DataSourceDefinition> Visible(IEnumerable<DataSourceDefinition> sources, bool credentials) =>
        sources.Select(source => Visible(source, credentials)).ToList();

    public static List<DatabaseConnection> Visible(IEnumerable<DatabaseConnection> connections, bool credentials) =>
        connections.Select(connection => Visible(connection, credentials)).ToList();

    /// <summary>403 for a caller that may not open new data-access surface. The message is localized in transit.</summary>
    public static IResult Forbidden(string message) =>
        Results.Json(new { error = message }, statusCode: StatusCodes.Status403Forbidden);
}
