namespace CloudDrive.Application;

public record SharedAccess(Guid ShareId, Guid RootId, string Name, bool Folder);
