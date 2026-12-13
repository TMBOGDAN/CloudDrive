using CloudDrive.Api.Validation;
using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Identity;

public sealed class LoginRequestValidator : IRequestValidator<LoginRequest>
{
    public void Validate(LoginRequest request)
    {
        if (!AuthInput.ValidEmail(request.Email) || string.IsNullOrEmpty(request.Password))
            throw new RuleException("invalid_credentials", "The email or password is incorrect, or the account is unavailable.", 401);
    }
}
