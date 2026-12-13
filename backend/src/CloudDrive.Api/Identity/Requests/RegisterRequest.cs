namespace CloudDrive.Api.Identity;

public record RegisterRequest(string Email, string Password, string DisplayName);
