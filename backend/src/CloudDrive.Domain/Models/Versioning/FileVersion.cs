namespace CloudDrive.Domain.Models.Versioning;

public sealed class FileVersion
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid FileId { get; set; }
    public Guid ObjectId { get; set; }
    public long Number { get; set; }
    public long Size { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
