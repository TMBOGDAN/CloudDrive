namespace CloudDrive.Api.Identity;

public record ResetRequest(string Email, string Token, string Password);
