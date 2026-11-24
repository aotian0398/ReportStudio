using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ReportStudio.Tenancy;

public sealed record FileLink(string TenantId, string Kind, string FileName, DateTimeOffset ExpiresAt);

/// <summary>
/// Issues and validates short-lived download tokens, so generated files are never
/// reachable by guessing a URL and links expire on their own.
/// </summary>
public sealed class FileLinkService
{
    private readonly byte[] _secret;

    public FileLinkService(string systemDir, string? configuredSecret = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredSecret))
        {
            _secret = Encoding.UTF8.GetBytes(configuredSecret);
            return;
        }

        var path = Path.Combine(systemDir, "signing.key");
        if (File.Exists(path))
        {
            _secret = Convert.FromBase64String(File.ReadAllText(path).Trim());
            return;
        }

        _secret = RandomNumberGenerator.GetBytes(32);
        Directory.CreateDirectory(systemDir);
        File.WriteAllText(path, Convert.ToBase64String(_secret));
    }

    public string Create(string tenantId, string kind, string fileName, TimeSpan ttl)
    {
        var expires = DateTimeOffset.UtcNow.Add(ttl);
        var payload = $"{tenantId}|{kind}|{fileName}|{expires.ToUnixTimeSeconds()}";
        var encoded = Base64Url(Encoding.UTF8.GetBytes(payload));
        return encoded + "." + Base64Url(Sign(encoded));
    }

    public bool TryResolve(string? token, out FileLink link)
    {
        link = null!;
        if (string.IsNullOrWhiteSpace(token)) return false;

        var parts = token.Split('.');
        if (parts.Length != 2) return false;

        byte[] expected = Sign(parts[0]);
        byte[] actual;
        try { actual = FromBase64Url(parts[1]); }
        catch { return false; }
        if (actual.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(actual, expected))
            return false;

        string payload;
        try { payload = Encoding.UTF8.GetString(FromBase64Url(parts[0])); }
        catch { return false; }

        var fields = payload.Split('|');
        if (fields.Length != 4) return false;
        if (!long.TryParse(fields[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var unix)) return false;

        var expires = DateTimeOffset.FromUnixTimeSeconds(unix);
        if (expires <= DateTimeOffset.UtcNow) return false;

        link = new FileLink(fields[0], fields[1], fields[2], expires);
        return true;
    }

    private byte[] Sign(string encoded) =>
        HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes(encoded));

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
}
