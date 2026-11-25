using ReportStudio.Tenancy;

namespace ReportStudio.Storage.Persistence;

/// <summary>
/// Persistence for the tenant registry (tenants, their hashed API keys and memberships).
/// The JSON implementation keeps the historical <c>data/system/tenants.json</c> layout;
/// the PostgreSQL implementation is the first stage of the multi-instance migration.
/// </summary>
public interface ITenantRepository
{
    IReadOnlyList<Tenant> Load();

    /// <summary>Inserts or updates one tenant, including its memberships.</summary>
    void Save(Tenant tenant);

    /// <summary>Bulk write, used for bootstrap and for migrations.</summary>
    void SaveAll(IReadOnlyList<Tenant> tenants);
}

/// <summary>Persistence for platform accounts (email + PBKDF2 password hash).</summary>
public interface IPlatformUserRepository
{
    IReadOnlyList<PlatformUser> Load();

    /// <summary>Inserts or updates one account.</summary>
    void Save(PlatformUser user);

    /// <summary>Bulk write, used for bootstrap and for migrations.</summary>
    void SaveAll(IReadOnlyList<PlatformUser> users);
}
