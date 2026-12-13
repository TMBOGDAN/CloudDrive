namespace CloudDrive.Api;

public record CopyRequest(Guid DestinationParentId, string Name);
