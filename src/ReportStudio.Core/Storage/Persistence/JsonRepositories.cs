using ReportStudio.Tenancy;

namespace ReportStudio.Storage.Persistence;

/// <summary>Tenant registry persisted as one JSON document (the default, single-instance backend).</summary>
public sealed class JsonTenantRepository : ITenantRepository
{
    private readonly string _file;

    public JsonTenantRepository(string file) => _file = file;

    public string FilePath => _file;

    public IReadOnlyList<Tenant> Load() => Json.Read<List<Tenant>>(_file) ?? new List<Tenant>();

    /// <summary>
    /// Re-reads the file before writing so a second process (or an earlier write in this
    /// process) is not silently overwritten. The JSON backend is not multi-instance safe;
    /// use PostgreSQL for that.
    /// </summary>
    public void Save(Tenant tenant)
    {
        var tenants = Load().ToList();
        var index = tenants.FindIndex(t => string.Equals(t.Id, tenant.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) tenants[index] = tenant;
        else tenants.Add(tenant);
        Json.Write(_file, tenants);
    }

    public void SaveAll(IReadOnlyList<Tenant> tenants) => Json.Write(_file, tenants);
}

/// <summary>Platform accounts persisted as one JSON document (the default backend).</summary>
public sealed class JsonPlatformUserRepository : IPlatformUserRepository
{
    private readonly string _file;

    public JsonPlatformUserRepository(string file) => _file = file;

    public string FilePath => _file;

    public IReadOnlyList<PlatformUser> Load() => Json.Read<List<PlatformUser>>(_file) ?? new List<PlatformUser>();

    public void Save(PlatformUser user)
    {
        var users = Load().ToList();
        var index = users.FindIndex(u => string.Equals(u.Id, user.Id, StringComparison.Ordinal));
        if (index >= 0) users[index] = user;
        else users.Add(user);
        Json.Write(_file, users);
    }

    public void SaveAll(IReadOnlyList<PlatformUser> users) => Json.Write(_file, users);
}
