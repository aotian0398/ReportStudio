using System.Security.Cryptography;
using System.Text;
using ReportStudio.Seed;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Agent;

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
    private readonly Dictionary<string, MetricSnapshotStore> _metricSnapshots = new(StringComparer.OrdinalIgnoreCase);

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

    /// <summary>Per-account AI assistant conversation history of one tenant.</summary>
    public IAgentConversationStore AgentConversationsFor(string tenantId) => _storage.CreateAgentConversations(tenantId);

    /// <summary>Workspace AI skills (business terminology) of one tenant.</summary>
    public IAgentSkillStore AgentSkillsFor(string tenantId) => _storage.CreateAgentSkills(tenantId);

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

    /// <summary>Per-tenant metric snapshots (manual and scheduled captures of project metric sets).</summary>
    public MetricSnapshotStore MetricSnapshotsFor(string tenantId)
    {
        lock (_gate)
        {
            if (_metricSnapshots.TryGetValue(tenantId, out var existing)) return existing;
            var store = _storage.CreateMetricSnapshots(tenantId);
            _metricSnapshots[tenantId] = store;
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

    // ---------------------------------------------------------------- custom roles

    /// <summary>The tenant-defined roles (Owner / Member are built in and not included).</summary>
    public IReadOnlyList<TenantRoleDefinition> CustomRolesFor(string tenantId)
    {
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            return tenant?.CustomRoles?.ToList() ?? new List<TenantRoleDefinition>();
        }
    }

    /// <summary>
    /// Resolves a requested role name to its stored spelling. Returns null when the name is blank
    /// or is not a role of this tenant.
    /// </summary>
    public string? ResolveRole(string tenantId, string? role)
    {
        var text = (role ?? "").Trim();
        if (text.Length == 0) return null;
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            return tenant is null ? null : ResolveRole(tenant, text);
        }
    }

    /// <summary>
    /// Creates a tenant-defined role. Roles are only used by row-level security; they grant no
    /// functional permissions. Only callers that manage the tenant should reach this method.
    /// </summary>
    public (TenantRoleDefinition? Role, string? Error) AddRole(string tenantId, string? name)
    {
        var text = (name ?? "").Trim();
        if (text.Length == 0) return (null, "请填写角色名称");
        if (text.Length > 30) return (null, "角色名称最多 30 个字符");
        if (text.Any(char.IsControl)) return (null, "角色名称不能包含控制字符");
        if (text.IndexOfAny(new[] { '/', '\\', '?', '#', '%' }) >= 0)
            return (null, "角色名称不能包含 / \\ ? # % 等字符");
        if (TenantRoles.IsBuiltIn(text))
            return (null, "角色名不能与内置角色（Owner / Member）重复");

        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            if (tenant is null) return (null, "租户不存在");
            tenant.CustomRoles ??= new List<TenantRoleDefinition>();
            if (tenant.CustomRoles.Any(r => string.Equals((r.Name ?? "").Trim(), text, StringComparison.OrdinalIgnoreCase)))
                return (null, $"角色「{text}」已存在");
            if (tenant.CustomRoles.Count >= 50) return (null, "自定义角色最多 50 个");

            var role = new TenantRoleDefinition { Name = text, CreatedAt = DateTime.Now };
            tenant.CustomRoles.Add(role);
            _repository.Save(tenant);
            return (role, null);
        }
    }

    /// <summary>Removes an unused custom role. Built-in roles cannot be removed.</summary>
    public (bool Removed, string? Error) RemoveRole(string tenantId, string? roleName)
    {
        var text = (roleName ?? "").Trim();
        if (text.Length == 0) return (false, "请指定角色");
        if (TenantRoles.IsBuiltIn(text)) return (false, "内置角色不能删除");

        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            if (tenant is null) return (false, "租户不存在");
            var role = tenant.CustomRoles?.FirstOrDefault(r =>
                string.Equals((r.Name ?? "").Trim(), text, StringComparison.OrdinalIgnoreCase));
            if (role is null) return (false, "角色不存在");
            if (tenant.Members.Any(m => string.Equals(m.Role, role.Name, StringComparison.OrdinalIgnoreCase)))
                return (false, "该角色还有成员在使用，请先为这些成员更换角色");

            tenant.CustomRoles!.Remove(role);
            _repository.Save(tenant);
            return (true, null);
        }
    }

    public bool AddMember(string tenantId, string userId, string? role = TenantRoles.Member)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(userId)) return false;
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            if (tenant is null) return false;
            if (tenant.Members.Any(m => string.Equals(m.UserId, userId, StringComparison.Ordinal))) return false;
            var resolved = ResolveRole(tenant, role ?? TenantRoles.Member);
            if (resolved is null) return false;
            tenant.Members.Add(new TenantMember
            {
                UserId = userId,
                Role = resolved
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
            if (tenant is null || member is null) return false;
            var resolved = ResolveRole(tenant, role ?? TenantRoles.Member);
            if (resolved is null) return false;
            member.Role = resolved;
            // Owners are never restricted; drop stale project/folder scopes when promoted.
            if (string.Equals(resolved, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase))
                tenant.ProjectGrants?.RemoveAll(g => string.Equals(g.UserId, userId, StringComparison.Ordinal));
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
            if (removed)
            {
                tenant.ProjectGrants?.RemoveAll(g => string.Equals(g.UserId, userId, StringComparison.Ordinal));
                _repository.Save(tenant);
            }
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

    // ---------------------------------------------------------------- project / folder grants

    /// <summary>Project/folder scopes configured for one member (empty = unrestricted).</summary>
    public IReadOnlyList<TenantProjectScope> GrantsFor(string tenantId, string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return Array.Empty<TenantProjectScope>();
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            var grant = tenant?.ProjectGrants?.FirstOrDefault(g =>
                string.Equals(g.UserId, userId, StringComparison.Ordinal));
            return grant?.Scopes?.ToList() ?? new List<TenantProjectScope>();
        }
    }

    /// <summary>
    /// Replaces the project/folder scopes of one member. An empty list removes the restriction
    /// (the member can access every project again). Returns false when the user is not a member.
    /// </summary>
    public bool SetGrants(string tenantId, string userId, IEnumerable<TenantProjectScope> scopes)
    {
        if (string.IsNullOrWhiteSpace(userId)) return false;
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            if (tenant is null) return false;
            if (!tenant.Members.Any(m => string.Equals(m.UserId, userId, StringComparison.Ordinal))) return false;

            tenant.ProjectGrants ??= new List<TenantProjectGrant>();
            tenant.ProjectGrants.RemoveAll(g => string.Equals(g.UserId, userId, StringComparison.Ordinal));

            var normalized = scopes
                .Where(scope => scope is not null)
                .Select(scope => new TenantProjectScope
                {
                    Project = ReportStudio.Models.ProjectDefaults.Normalize(scope.Project),
                    Folders = (scope.Folders ?? new List<string>())
                        .Select(folder => ReportStudio.Storage.ReportStore.NormalizeFolder(folder) ?? "")
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList()
                })
                .GroupBy(scope => scope.Project, StringComparer.OrdinalIgnoreCase)
                .Select(group => new TenantProjectScope
                {
                    Project = group.First().Project,
                    // An empty folder list on any scope for a project grants the whole project.
                    Folders = group.Any(scope => scope.Folders.Count == 0)
                        ? new List<string>()
                        : group.SelectMany(scope => scope.Folders).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                })
                .ToList();

            if (normalized.Count > 0)
                tenant.ProjectGrants.Add(new TenantProjectGrant { UserId = userId, Scopes = normalized });
            _repository.Save(tenant);
            return true;
        }
    }

    // ---------------------------------------------------------------- notification subscriptions

    public IReadOnlyList<ReportStudio.Notifications.NotificationSubscription> NotificationSubscriptionsFor(string tenantId)
    {
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            return tenant?.NotificationSubscriptions?.ToList() ?? new List<ReportStudio.Notifications.NotificationSubscription>();
        }
    }

    /// <summary>Adds or replaces one notification subscription (blank id gets a generated one).</summary>
    public ReportStudio.Notifications.NotificationSubscription? SaveNotificationSubscription(string tenantId,
        ReportStudio.Notifications.NotificationSubscription subscription)
    {
        if (subscription is null) return null;
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            if (tenant is null) return null;
            tenant.NotificationSubscriptions ??= new List<ReportStudio.Notifications.NotificationSubscription>();
            var id = string.IsNullOrWhiteSpace(subscription.Id)
                ? "ntf_" + Guid.NewGuid().ToString("N")[..10]
                : subscription.Id.Trim();
            subscription.Id = id;
            var index = tenant.NotificationSubscriptions.FindIndex(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) tenant.NotificationSubscriptions[index] = subscription;
            else tenant.NotificationSubscriptions.Add(subscription);
            _repository.Save(tenant);
            return subscription;
        }
    }

    public bool DeleteNotificationSubscription(string tenantId, string id)
    {
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            if (tenant?.NotificationSubscriptions is null) return false;
            var removed = tenant.NotificationSubscriptions.RemoveAll(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return false;
            _repository.Save(tenant);
            return true;
        }
    }

    // ---------------------------------------------------------------- share / embed tokens

    public IReadOnlyList<ShareToken> ShareTokensFor(string tenantId)
    {
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            return tenant?.ShareTokens?.ToList() ?? new List<ShareToken>();
        }
    }

    public ShareToken? SaveShareToken(string tenantId, ShareToken token)
    {
        if (token is null) return null;
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            if (tenant is null) return null;
            tenant.ShareTokens ??= new List<ShareToken>();
            if (string.IsNullOrWhiteSpace(token.Id))
                token.Id = "shr_" + Guid.NewGuid().ToString("N")[..10];
            var index = tenant.ShareTokens.FindIndex(item =>
                string.Equals(item.Id, token.Id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) tenant.ShareTokens[index] = token;
            else tenant.ShareTokens.Add(token);
            _repository.Save(tenant);
            return token;
        }
    }

    public bool RevokeShareToken(string tenantId, string id)
    {
        lock (_gate)
        {
            var tenant = _tenants.FirstOrDefault(t => string.Equals(t.Id, tenantId, StringComparison.OrdinalIgnoreCase));
            var token = tenant?.ShareTokens?.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (token is null) return false;
            if (token.RevokedAt is null)
            {
                token.RevokedAt = DateTime.Now;
                _repository.Save(tenant!);
            }
            return true;
        }
    }

    /// <summary>
    /// Resolves a raw share token to its active tenant and token. Revoked, expired and unknown
    /// tokens return null; tenants marked disabled are treated as unknown.
    /// </summary>
    public (Tenant Tenant, ShareToken Token)? ResolveShareToken(string? rawToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return null;
        var hash = ShareTokenKeys.Hash(rawToken);
        var now = DateTime.Now;
        lock (_gate)
        {
            foreach (var tenant in _tenants)
            {
                if (tenant.Disabled) continue;
                var token = tenant.ShareTokens?.FirstOrDefault(item =>
                    !string.IsNullOrEmpty(item.TokenHash) &&
                    CryptographicOperations.FixedTimeEquals(
                        Encoding.UTF8.GetBytes(item.TokenHash), Encoding.UTF8.GetBytes(hash)));
                if (token is not null && token.IsActive(now)) return (tenant, token);
            }
        }
        return null;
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

    /// <summary>Maps a role name to the stored spelling, or null when it is not a role of the tenant.</summary>
    private static string? ResolveRole(Tenant tenant, string? role)
    {
        var text = (role ?? "").Trim();
        if (text.Length == 0) return null;
        if (string.Equals(text, TenantRoles.Owner, StringComparison.OrdinalIgnoreCase)) return TenantRoles.Owner;
        if (string.Equals(text, TenantRoles.Member, StringComparison.OrdinalIgnoreCase)) return TenantRoles.Member;
        return tenant.CustomRoles?
            .FirstOrDefault(r => string.Equals((r.Name ?? "").Trim(), text, StringComparison.OrdinalIgnoreCase))?
            .Name.Trim();
    }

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
