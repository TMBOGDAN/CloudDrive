namespace CloudDrive.Application;

public record ShareCreated(Guid Id, string Token, DateTimeOffset? ExpiresAt);
