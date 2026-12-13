namespace CloudDrive.Application;

public record ShareRequest(bool Private, DateTimeOffset? ExpiresAt = null, Guid[]? Recipients = null);
