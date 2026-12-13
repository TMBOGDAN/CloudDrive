namespace CloudDrive.Api;

public record FolderRequest(Guid ParentId, string Name);
