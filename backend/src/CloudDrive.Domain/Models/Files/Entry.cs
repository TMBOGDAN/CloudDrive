namespace CloudDrive.Domain.Models.Files;

public sealed class Entry
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid DriveId { get; set; }
    public Guid? ParentId { get; set; }
    public EntryKind Kind { get; set; }
    public string Name { get; set; } = "";
    public string NormalizedName { get; set; } = "";
    public Guid? CurrentVersionId { get; set; }
    public long Revision { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? PurgeJobId { get; set; }
    public string MetadataJson { get; set; } = "{}";
}
