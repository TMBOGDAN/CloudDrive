namespace CloudDrive.Api;

public record RestoreRequest(Guid? DestinationParentId = null, string? Name = null);
