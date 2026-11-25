using System.Security.Cryptography;
using System.Text;
using ReportStudio.Storage.Persistence;

namespace ReportStudio.Tenancy;

/// <summary>
/// Platform accounts (email + PBKDF2 hash). Persistence goes through
/// <see cref="IPlatformUserRepository"/>: <c>data/system/platform-users.json</c> by default,
/// PostgreSQL when <c>Storage:Provider=postgres</c>.
/// </summary>
public sealed class PlatformUserStore
{
    private readonly IPlatformUserRepository _repository;
    private readonly object _gate = new();
    private List<PlatformUser> _users = new();

    /// <summary>JSON-backed store living in <paramref name="systemDir"/> (default backend).</summary>
    public PlatformUserStore(string systemDir) : this(JsonRepository(systemDir))
    {
    }

    public PlatformUserStore(IPlatformUserRepository repository)
    {
        _repository = repository;
        Load();
    }

    public IReadOnlyList<PlatformUser> Users
    {
        get { lock (_gate) return _users.ToList(); }
    }

    public PlatformUser? FindByEmail(string email)
    {
        lock (_gate)
            return _users.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase));
    }

    public PlatformUser? FindById(string id)
    {
        lock (_gate)
            return _users.FirstOrDefault(u => u.Id == id);
    }

    public bool HasAnyUser()
    {
        lock (_gate) return _users.Count > 0;
    }

    public (PlatformUser user, string? tempPassword) Create(string email, string? password, string role, string? defaultTenantId, bool mustChangePassword = false)
    {
        email = (email ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(email)) throw new ArgumentException("Email is required");
        lock (_gate)
        {
            if (_users.Any(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("该邮箱已存在");
        }

        var pwd = string.IsNullOrWhiteSpace(password) ? GeneratePassword() : password!;
        var user = new PlatformUser
        {
            Id = "u_" + Guid.NewGuid().ToString("N")[..10],
            Email = email,
            PasswordHash = HashPassword(pwd),
            Role = string.IsNullOrWhiteSpace(role) ? "User" : role,
            IsDisabled = false,
            CreatedAt = DateTime.Now,
            DefaultTenantId = defaultTenantId
        };

        lock (_gate)
        {
            _users.Add(user);
            _repository.Save(user);
        }
        return (user, string.IsNullOrWhiteSpace(password) ? pwd : null);
    }

    public bool ValidatePassword(PlatformUser user, string password)
    {
        return VerifyPassword(user.PasswordHash, password);
    }

    public void SetPassword(string userId, string newPassword)
    {
        lock (_gate)
        {
            var u = _users.FirstOrDefault(x => x.Id == userId) ?? throw new InvalidOperationException("用户不存在");
            u.PasswordHash = HashPassword(newPassword);
            _repository.Save(u);
        }
    }

    public bool SetDefaultTenant(string userId, string? tenantId)
    {
        lock (_gate)
        {
            var user = _users.FirstOrDefault(x => x.Id == userId);
            if (user is null) return false;
            user.DefaultTenantId = string.IsNullOrWhiteSpace(tenantId) ? null : tenantId.Trim();
            _repository.Save(user);
            return true;
        }
    }

    public bool SetDisabled(string userId, bool disabled)
    {
        lock (_gate)
        {
            var u = _users.FirstOrDefault(x => x.Id == userId);
            if (u is null) return false;
            u.IsDisabled = disabled;
            _repository.Save(u);
            return true;
        }
    }

    /// <summary>
    /// Re-reads accounts from the repository. Another instance may have registered or
    /// disabled a user, so a multi-instance deployment refreshes this cache periodically.
    /// </summary>
    public void ReloadFromRepository() => Load();

    private void Load()
    {
        var users = _repository.Load();
        lock (_gate) _users = users.ToList();
    }

    private static IPlatformUserRepository JsonRepository(string systemDir)
    {
        Directory.CreateDirectory(systemDir);
        return new JsonPlatformUserRepository(Path.Combine(systemDir, "platform-users.json"));
    }

    private static string GeneratePassword()
    {
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
    }

    private static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, 100_000, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    private static bool VerifyPassword(string stored, string password)
    {
        try
        {
            var parts = stored.Split('$');
            if (parts.Length != 3 || parts[0] != "pbkdf2") return false;
            var salt = Convert.FromBase64String(parts[1]);
            var expected = Convert.FromBase64String(parts[2]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, 100_000, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch { return false; }
    }
}
