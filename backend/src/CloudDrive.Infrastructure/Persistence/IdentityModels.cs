using Microsoft.AspNetCore.Identity;

namespace CloudDrive.Infrastructure.Persistence;

public sealed class AppUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = "";
    public string Theme { get; set; } = "System";
    public long AuthRevision { get; set; } = 1;
    public bool Disabled { get; set; }
}
public sealed class SessionFamily
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public DateTimeOffset AbsoluteExpiry { get; set; } = DateTimeOffset.UtcNow.AddDays(30);
    public bool Revoked { get; set; }
}
public sealed class RefreshSession
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid FamilyId { get; set; }
    public string TokenHash { get; set; } = "";
    public bool Consumed { get; set; }
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddDays(7);
}
