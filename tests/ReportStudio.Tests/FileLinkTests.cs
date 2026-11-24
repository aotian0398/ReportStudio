using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

public class FileLinkTests
{
    private static FileLinkService NewService()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "links", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return new FileLinkService(dir, "test-secret");
    }

    [Fact]
    public void Round_trips_a_signed_link()
    {
        var links = NewService();
        var token = links.Create("t_abc", "reports", "报告_20261120.docx", TimeSpan.FromMinutes(5));

        Assert.True(links.TryResolve(token, out var link));
        Assert.Equal("t_abc", link.TenantId);
        Assert.Equal("reports", link.Kind);
        Assert.Equal("报告_20261120.docx", link.FileName);
        Assert.True(link.ExpiresAt > DateTimeOffset.UtcNow);
    }

    [Fact]
    public void Expired_links_are_rejected()
    {
        var links = NewService();
        var token = links.Create("t_abc", "reports", "a.docx", TimeSpan.FromSeconds(-1));
        Assert.False(links.TryResolve(token, out _));
    }

    [Fact]
    public void Tampered_tokens_are_rejected()
    {
        var links = NewService();
        var token = links.Create("t_abc", "reports", "a.docx", TimeSpan.FromMinutes(5));
        var parts = token.Split('.');
        var payload = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(Pad(parts[0])));
        var forgedPayload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload.Replace("t_abc", "t_zzz")))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.False(links.TryResolve(forgedPayload + "." + parts[1], out _));
        Assert.False(links.TryResolve("garbage", out _));
        Assert.False(links.TryResolve(null, out _));
    }

    [Fact]
    public void Other_secrets_do_not_validate()
    {
        var a = NewService();
        var dir = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "links", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var b = new FileLinkService(dir, "another-secret");

        var token = a.Create("t_abc", "reports", "a.docx", TimeSpan.FromMinutes(5));
        Assert.False(b.TryResolve(token, out _));
    }

    private static string Pad(string value)
    {
        var text = value.Replace('-', '+').Replace('_', '/');
        var remainder = text.Length % 4;
        return remainder switch
        {
            2 => text + "==",
            3 => text + "=",
            _ => text
        };
    }
}
