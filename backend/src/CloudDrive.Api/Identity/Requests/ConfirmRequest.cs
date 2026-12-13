namespace CloudDrive.Api.Identity;

public record ConfirmRequest(Guid UserId, string Token);
