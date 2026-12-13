namespace CloudDrive.Domain.Models.Storage;

public sealed class BackgroundJob
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Kind { get; set; } = "";
    public Guid SubjectId { get; set; }
    public string? ObjectKey { get; set; }
    public DateTimeOffset AvailableAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LeaseUntil { get; set; }
    public long LeaseToken { get; set; }
    public int Attempts { get; set; }
    public bool Done { get; set; }
    public string? Error { get; set; }
}
