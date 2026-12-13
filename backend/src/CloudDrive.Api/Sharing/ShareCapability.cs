namespace CloudDrive.Api;

internal sealed record ShareCapability(Guid Share, Guid Root, Guid? Actor, DateTimeOffset Expires);
