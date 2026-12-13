namespace CloudDrive.Application;

public record EntryPage(IReadOnlyList<EntryDto> Items, string? NextCursor);
