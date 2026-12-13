namespace CloudDrive.Application;

public record ContentDescriptor(Guid EntryId, Guid VersionId, string Name, string Key, long Size, string Hash, string MediaType);
