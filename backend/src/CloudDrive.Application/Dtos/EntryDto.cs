namespace CloudDrive.Application;

public record EntryDto(Guid Id, Guid DriveId, Guid? ParentId, string Kind, string Name, long? SizeBytes,
    string? MediaType, long Revision, DateTimeOffset UpdatedAt, bool CanEdit, bool IsOwner);
