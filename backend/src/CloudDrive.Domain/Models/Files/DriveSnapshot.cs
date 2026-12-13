namespace CloudDrive.Domain.Models.Files;

public sealed class DriveSnapshot
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid DriveId { get; set; }
    public Guid OwnerId { get; set; }
    public Guid JobId { get; set; }
    public long BaseSequence { get; set; }
    public bool Ready { get; set; }
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddHours(24);
}
