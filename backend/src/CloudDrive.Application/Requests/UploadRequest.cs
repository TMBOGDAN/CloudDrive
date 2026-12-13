namespace CloudDrive.Application;

public record UploadRequest(Guid ParentId, string Name, long SizeBytes, string? Sha256 = null, Guid? TargetFileId = null, long? BaseRevision = null);
