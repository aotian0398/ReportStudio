using System.Security.Cryptography;
using System.Text;
using ReportStudio.Seed;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;

namespace ReportStudio.Tenancy;

/// <summary>
/// Owns tenants, their API keys, data directories and cached stores. One instance per process.
/// Tenant metadata (including hashed keys and memberships) is persisted through
/// <see cref="ITenantRepository"/>: <c>data/system/tenants.json</c> by default, PostgreSQL
/// when <c>Storage:Provider=postgres</c>.
/// </summary>
public sealed class TenantRegistry
{
    public const string DefaultTenantId = "default";

    private readonly object _gate = new();
    private readonly string _dataRoot;
    private readonly ITenantRepository _repository;
    private readonly ITenantStorage _storage;
    private readonly List<Tenant> _tenants = new();
    private readonly Dictionary<string, ReportStore> _stores = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, JobStore> _jobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SnapshotStore> _snapshots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>JSON-backed registry rooted at <paramref name="dataRoot"/> (default backend).</summary>
    public TenantRegistry(string dataRoot) : this(dataRoot, null, null)
    {
    }

    /// <param name="repository">Tenant metadata backend; JSON files under <c>system/</c> when null.</param>
    /// <param name="storage">
    /// Builds each tenant's definition store, job history and snapshot store. Null uses JSON
    /// files under the tenant directory; a PostgreSQL deployment passes the database-backed one.
    /// </param>
    public TenantRegistry(string dataRoot, ITenantRepository? repository, ITenantStorage? storage = null)
    {
        _dataRoot = Path.GetFullPath(dataRoot);
        SystemDir = Path.Combine(_dataRoot, "system");
        Directory.CreateDirectory(SystemDir);
        Directory.CreateDirectory(Path.Combine(_dataRoot, "tenants"));

        _repository = repository ?? new JsonTenantRepository(TenantsFile);
        _storage = storage ?? new JsonTenantStorage(_dataRoot);
        Load();
        EnsureDefaultTenant();
    }

    public string SystemDir { get; }

    public string TenantsFile => Path.Combine(SystemDir, "tenants.json");

    public string BootstrapKeyFile => Path.Combine(SystemDir, "bootstrap.api-key");

    public IReadOnlyList<Tenant> Tenants
    {
        get { lock (_gate) return _tenants.ToList(); }
    }

    // ---------------------------------------------------------------- lookup

    public Tenant? Find(string id)
    {
        lock (_gate)
            return _tenants.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Resolves a bearer key to an enabled tenant. Keys are compared against salted hashes.</summary>
    public Tenant? Authenticate(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return null;
        var key = apiKey.Trim();
        List<Tenant> candidates;
        lock (_gate)
            candidates = _tenants.Where(t => !t.Disabled).ToList();

        // Only hash candidates whose prefix matches; the prefix is not secret.
        foreach (var tenant in candidates)
        {
            if (tenant.KeyPrefix.Length > 0 && !key.StartsWith(tenant.KeyPrefix, StringComparison.Ordinal))
                continue;
            if (Verify(key, tenant.KeySalt, tenant.KeyHash)) return tenant;
        }
        return null;
    }

    // ---------------------------------------------------------------- storage

    public AppPaths PathsFor(string tenantId) =>
        new(Path.Combine(_dataRoot, "tenants", ValidateId(tenantId), "data"));

    public ReportStore StoreFor(string tenantId)
    {
        lock (_gate)
        {
            if (_stores.TryGetValue(tenantId, out var existing)) return existing;
            var store = _storage.CreateStore(tenantId);
            _stores[tenantId] = store;
            return store;
        }
    }

    /// <summary>
    /// Reloads the definitions of every tenant already opened in this process. Used by the
    /// multi-instance cache refresh so another instance's edits become visible.
    /// </summary>
    public void ReloadStores()
    {
        List<ReportStore> stores;
        lock (_gate) stores = _stores.Values.ToList();
        foreach (var store in stores) store.Reload();
    }

    public JobStore JobsFor(string tenantId)
    {
        lock (_gate)
        {
            if (_jobs.TryGetValue(tenantId, out var existing)) return existing;
            var store = _storage.CreateJobs(tenantId);
            _jobs[tenantId] = store;
            return store;
        }
    }

    /// <summary>Templates / reports / images / uploads of one tenant.</summary>
    public IBlobStore BlobsFor(string tenantId) => _storage.CreateBlobs(tenantId);

    /// <summary>Datasource input files (uploads / samples / database files) of one tenant.</summary>
    public IDataFileStore DataFilesFor(string tenantId) => _storage.CreateDataFiles(tenantId);

    public SnapshotStore SnapshotsFor(string tenantId)
    {
        lock (_gate)
        {
            if (_snapshots.TryGetValue(tenantId, out var existing)) return existing;
            var store = _storage.CreateSnapshots(tenantId);
            _snapshots[tenantId] = store;
            return store;
        }
    }

    // ---------------------------------------------------------------- admin

    /// <summary>Creates a tenant, returning the plaintext API key (only shown once).</summary>
    public (Tenant Tenant, string Key) Create(string name, bool seedSamples, string? ownerUserId = null,
        string ownerRole = TenantRoles.Owner)
    {
        var id = "t_" + NewId();
        var key = NewApiKey();
        var (salt, hash) = Hash(key);

        var tenant = new Tenant
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? "新租户" : name.Trim(),
            KeySalt = salt,
            KeyHash = hash,
            KeyPrefix = key[..Math.Min(12, key.Length)]
        };

        var paths = PathsFor(id);
        var store = StoreFor(id);
        if (seedSamples) SampleSeeder.Ensure(store, paths);
        else store.SaveAll();

        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(ownerUserId))
                tenant.Members.Add(new TenantMember
                {
                    UserId = ownerUserId,
                    Role = string.IsNullOrWhiteSpace(ownerRole) ? TenantRoles.Owner : ownerRole
                });
            _tenants.Add(tenant);
            _repository.Save(tenant);
        }
        return (tenant, key);
    }

    public string? RotateKey(string tenantId)
    {
        var tenant = Find(tenantId);
        if (tenant is null) return null;

        var key = NewApiKey();
        var (salt, hash) = Hash(key);
        lock (_gate)
        {
            tenant.KeySalt = salt;
            tenant.KeyHash = hash;
            tenant.KeyPrefix = key[..Math.Min(12, key.Length)];
            _repository.Save(tenant);
        }
        return key;
    }

    public bool SetDisabled(string tenantId, bool disabled)
    {
        var tenant = Find(tenantId);
        if (tenant is null) return false;
        lock (_gate)
        {
            tenant.Disabled = disabled;
            _repository.Save(tenant);
        }
        return true;
    }

    // ---------------------------------------------------------------- memberships

    public IReadOnlyList<Tenant> TenantsForUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return Array.Empty<Tenant>();
        lock (_gate)
            return _tenants
                .Where(t => !t.Disabled && t.Members.Any(m => string.Equals(m.UserId, userId, StringComparison.Ordinal)))
                .OrderBy(t => t.Name, StringComparer.CurrentCulture)
                .ToList();
    }

    public TenantMember? MemberOf(string tenantId, string userId)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(userId)) return null;
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            return tenant?.Members.FirstOrDefault(m => string.Equals(m.UserId, userId, StringComparison.Ordinal));
        }
    }

    public string? RoleOf(string tenantId, string userId) => MemberOf(tenantId, userId)?.Role;

    public bool AddMember(string tenantId, string userId, string? role = TenantRoles.Member)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(userId)) return false;
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            if (tenant is null) return false;
            if (tenant.Members.Any(m => string.Equals(m.UserId, userId, StringComparison.Ordinal))) return false;
            tenant.Members.Add(new TenantMember
            {
                UserId = userId,
                Role = NormalizeRole(role)
            });
            _repository.Save(tenant);
            return true;
        }
    }

    public bool SetMemberRole(string tenantId, string userId, string? role)
    {
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            var member = tenant?.Members.FirstOrDefault(m => string.Equals(m.UserId, userId, StringComparison.Ordinal));
            if (member is null) return false;
            member.Role = NormalizeRole(role);
            _repository.Save(tenant!);
            return true;
        }
    }

    public bool RemoveMember(string tenantId, string userId)
    {
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            if (tenant is null) return false;
            var removed = tenant.Members.RemoveAll(m => string.Equals(m.UserId, userId, StringComparison.Ordinal)) > 0;
            if (removed) _repository.Save(tenant);
            return removed;
        }
    }

    public int OwnerCount(string tenantId)
    {
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            return tenant?.Members.Count(m => string.Equals(m.Role, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase)) ?? 0;
        }
    }

    public bool Rename(string tenantId, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            if (tenant is null) return false;
            tenant.Name = name.Trim();
            _repository.Save(tenant);
            return true;
        }
    }

    /// <summary>
    /// Gives existing platform users a membership for their DefaultTenantId (first run after upgrade).
    /// The first user of a tenant, and platform administrators, become Owners.
    /// </summary>
    public int EnsureMemberships(IEnumerable<PlatformUser> users)
    {
        var changed = 0;
        lock (_gate)
        {
            var touched = new List<Tenant>();
            foreach (var user in users)
            {
                if (string.IsNullOrWhiteSpace(user.DefaultTenantId)) continue;
                var tenant = _tenants.FirstOrDefault(t =>
                    string.Equals(t.Id, user.DefaultTenantId, StringComparison.OrdinalIgnoreCase));
                if (tenant is null) continue;
                if (tenant.Members.Any(m => string.Equals(m.UserId, user.Id, StringComparison.Ordinal))) continue;

                var role = user.Role == "PlatformAdmin" || !tenant.Members.Any(m =>
                    string.Equals(m.Role, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase))
                    ? TenantRoles.Owner
                    : TenantRoles.Member;
                tenant.Members.Add(new TenantMember { UserId = user.Id, Role = role });
                touched.Add(tenant);
                changed++;
            }
            foreach (var tenant in touched) _repository.Save(tenant);
        }
        return changed;
    }

    private static string NormalizeRole(string? role) =>
        string.Equals(role, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase)
            ? TenantRoles.Owner
            : TenantRoles.Member;

    // ---------------------------------------------------------------- bootstrap / migration

    private void Load()
    {
        var tenants = _repository.Load();
        lock (_gate)
        {
            _tenants.Clear();
            _tenants.AddRange(tenants);
        }
    }

    /// <summary>
    /// Re-reads tenants from the repository. Other instances write tenants/users directly to
    /// PostgreSQL, so a multi-instance deployment refreshes this cache periodically.
    /// </summary>
    public void ReloadFromRepository() => Load();

    private void EnsureDefaultTenant()
    {
        if (Find(DefaultTenantId) is not null) return;

        // First run: migrate a legacy single-tenant data directory (files directly under data/).
        var legacyData = _dataRoot;
        var hasLegacy = File.Exists(Path.Combine(legacyData, "datasources.json"));

        var key = NewApiKey();
        var (salt, hash) = Hash(key);
        var tenant = new Tenant
        {
            Id = DefaultTenantId,
            Name = hasLegacy ? "默认租户" : "示例租户",
            KeySalt = salt,
            KeyHash = hash,
            KeyPrefix = key[..Math.Min(12, key.Length)]
        };

        var paths = PathsFor(tenant.Id);
        if (hasLegacy) CopyLegacyData(paths);
        else SampleSeeder.Ensure(StoreFor(tenant.Id), paths);

        if (hasLegacy) StoreFor(tenant.Id).Reload();

        lock (_gate)
        {
            _tenants.Add(tenant);
            _repository.Save(tenant);
        }

        File.WriteAllText(BootstrapKeyFile, key);
        Console.WriteLine($"ReportStudio: created tenant '{tenant.Id}'. API key written to {BootstrapKeyFile}");
    }

    /// <summary>Copies a pre-tenancy data/ directory into the default tenant.</summary>
    private void CopyLegacyData(AppPaths target)
    {
        foreach (var file in new[] { "datasources.json", "metrics.json", "tables.json", "templates.json" })
        {
            var source = Path.Combine(_dataRoot, file);
            if (File.Exists(source)) File.Copy(source, Path.Combine(target.DataDir, file), true);
        }

        foreach (var dir in new[] { "templates", "uploads", "reports" })
        {
            var source = Path.Combine(_dataRoot, dir);
            if (Directory.Exists(source)) CopyDirectory(source, Path.Combine(target.DataDir, dir));
        }

        // Relative datasource paths such as "samples/xxx.xlsx" resolve against the tenant root.
        var legacySamples = Path.Combine(Path.GetDirectoryName(_dataRoot) ?? _dataRoot, "samples");
        if (Directory.Exists(legacySamples))
            CopyDirectory(legacySamples, Path.Combine(target.Root, "samples"));
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
        foreach (var dir in Directory.EnumerateDirectories(source))
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    // ---------------------------------------------------------------- keys

    private static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

    private static string NewApiKey() =>
        "rsk_" + Base64Url(RandomNumberGenerator.GetBytes(24));

    private static (string Salt, string Hash) Hash(string apiKey)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Hmac(salt, apiKey);
        return (Base64Url(salt), Convert.ToHexString(hash));
    }

    private static bool Verify(string apiKey, string salt, string expectedHash)
    {
        try
        {
            var saltBytes = FromBase64Url(salt);
            var actual = Hmac(saltBytes, apiKey);
            var expected = Convert.FromHexString(expectedHash);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }

    private static byte[] Hmac(byte[] salt, string apiKey) =>
        SHA256.HashData(salt.Concat(Encoding.UTF8.GetBytes(apiKey)).ToArray());

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        var text = value.Replace('-', '+').Replace('_', '/');
        switch (text.Length % 4)
        {
            case 2: text += "=="; break;
            case 3: text += "="; break;
        }
        return Convert.FromBase64String(text);
    }

    private static string ValidateId(string tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId) ||
            !tenantId.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-'))
            throw new ArgumentException($"非法的租户 ID：{tenantId}");
        return tenantId;
    }
}
