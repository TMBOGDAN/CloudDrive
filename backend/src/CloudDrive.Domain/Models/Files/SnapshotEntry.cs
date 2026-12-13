namespace CloudDrive.Domain.Models.Files;

public sealed class SnapshotEntry
{
    public Guid SnapshotId { get; set; }
    public Guid EntryId { get; set; }
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = "";
    public EntryKind Kind { get; set; }
    public Guid? VersionId { get; set; }
    public long? Size { get; set; }
    public long Revision { get; set; }
}
