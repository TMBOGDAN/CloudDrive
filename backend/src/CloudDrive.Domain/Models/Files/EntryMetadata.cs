namespace CloudDrive.Domain.Models.Files;

public sealed class EntryMetadata
{
    public Guid EntryId { get; set; }
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}
