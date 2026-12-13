namespace CloudDrive.Domain.Models.Permissions;

public sealed class ResourceGrant
{
    public Guid EntryId { get; set; }
    public Guid UserId { get; set; }
    public bool Editor { get; set; }
    public bool Inherit { get; set; } = true;
    public DateTimeOffset? ExpiresAt { get; set; }
}
