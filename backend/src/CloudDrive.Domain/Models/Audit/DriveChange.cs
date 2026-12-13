namespace CloudDrive.Domain.Models.Audit;

public sealed class DriveChange
{
    public Guid DriveId { get; set; }
    public long Sequence { get; set; }
    public Guid EntryId { get; set; }
    public string Operation { get; set; } = "";
    public long Revision { get; set; }
}
