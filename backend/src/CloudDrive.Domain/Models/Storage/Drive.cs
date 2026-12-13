namespace CloudDrive.Domain.Models.Storage;

public sealed class Drive
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OwnerId { get; set; }
    public long QuotaBytes { get; set; } = 20L * 1024 * 1024 * 1024;
    public long UsedBytes { get; set; }
    public long ReservedBytes { get; set; }
    public long Sequence { get; set; }
    public long Revision { get; set; } = 1;
}
