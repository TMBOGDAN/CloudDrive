namespace CloudDrive.Api;

public record GrantRequest(bool Editor, bool Inherit = true, DateTimeOffset? ExpiresAt = null);
