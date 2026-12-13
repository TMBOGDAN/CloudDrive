namespace CloudDrive.Application;

public record SignedPart(int PartNumber, string Url, DateTimeOffset ExpiresAt, long ExpectedLength);
