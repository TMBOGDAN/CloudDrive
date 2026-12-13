using System.ComponentModel.DataAnnotations;

namespace CloudDrive.Api.Identity;

internal static class AuthInput
{
    public static bool ValidEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Length <= 256 && new EmailAddressAttribute().IsValid(email);

    public static bool ValidDisplayName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 100;
}
