using System.Security.Cryptography;
using System.Text;

namespace ReportStudio.Tenancy;

/// <summary>
/// A share / embed token for one resource (currently a dashboard). Only the SHA-256 hash of the
/// raw token is persisted; the raw value is returned once at creation. Anonymous callers present
/// the raw token under <c>/api/share/{token}</c>, which binds the owning tenant and evaluates the
/// resource read-only with the creator's row-security scope.
/// </summary>
public sealed class ShareToken
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = "";
    /// <summary>First characters of the raw token, shown in lists so tokens can be told apart.</summary>
    public string TokenPrefix { get; set; } = "";
    /// <summary>Resource kind: dashboard.</summary>
    public string Kind { get; set; } = ShareTokenKinds.Dashboard;
    public string ResourceId { get; set; } = "";
    public string Project { get; set; } = "";
    /// <summary>Row-security role of the creator (null = system identity, no row filter).</summary>
    public string? RowSecurityRole { get; set; }
    public bool AllowEmbed { get; set; } = true;
    public bool AllowData { get; set; } = true;
    public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    public bool IsActive(DateTime now) => RevokedAt is null && (ExpiresAt is null || ExpiresAt > now);
}

public static class ShareTokenKinds
{
    public const string Dashboard = "dashboard";
}

public static class ShareTokenKeys
{
    public const string RawTokenPrefix = "rst_";

    /// <summary>Creates a raw token plus the persisted hash and display prefix.</summary>
    public static (string RawToken, string TokenHash, string TokenPrefix) CreateRaw()
    {
        var raw = RawTokenPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        return (raw, Hash(raw), raw[..Math.Min(raw.Length, 10)]);
    }

    public static string Hash(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken.Trim()))).ToLowerInvariant();
}
