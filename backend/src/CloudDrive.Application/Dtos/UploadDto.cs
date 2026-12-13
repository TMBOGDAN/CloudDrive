namespace CloudDrive.Application;

public record UploadDto(Guid Id, string State, long ExpectedSize, long PartSize, int PartCount,
    IReadOnlyList<PartReceipt> ConfirmedParts, DateTimeOffset ExpiresAt, Guid? EntryId, string? FailureCode);
