namespace CloudDrive.Domain.Models.Storage;

public sealed class StoredObject
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid DriveId { get; set; }
    public string Key { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string MediaType { get; set; } = "application/octet-stream";
    public bool Deleting { get; set; }
}
