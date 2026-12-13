namespace CloudDrive.Domain.Models.Sharing;

public sealed class ShareLink
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid EntryId { get; set; }
    public string TokenHash { get; set; } = "";
    public bool Private { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public long Revision { get; set; } = 1;
}
