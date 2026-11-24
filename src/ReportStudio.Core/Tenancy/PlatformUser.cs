namespace ReportStudio.Tenancy;

public sealed class PlatformUser
{
    public string Id { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "User"; // PlatformAdmin | User
    public bool IsDisabled { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string? DefaultTenantId { get; set; }
}
