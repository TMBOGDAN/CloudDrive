using CloudDrive.Api.Validation;
using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Identity;

public sealed class RegisterRequestValidator : IRequestValidator<RegisterRequest>
{
    public void Validate(RegisterRequest request)
    {
        if (!AuthInput.ValidEmail(request.Email) || !AuthInput.ValidDisplayName(request.DisplayName) || string.IsNullOrEmpty(request.Password))
            throw new RuleException("invalid_registration", "Enter a valid email, password and display name.", 400);
    }
}
