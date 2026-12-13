namespace CloudDrive.Domain.Models.Audit;

public sealed class AuditEvent
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ActorId { get; set; }
    public Guid DriveId { get; set; }
    public Guid? EntryId { get; set; }
    public string Action { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}
