namespace CloudDrive.Application;

public record StorageUsage(long QuotaBytes, long UsedBytes, long ReservedBytes);
