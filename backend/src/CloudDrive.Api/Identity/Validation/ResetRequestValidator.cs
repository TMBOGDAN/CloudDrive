using CloudDrive.Api.Validation;
using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Identity;

public sealed class ResetRequestValidator : IRequestValidator<ResetRequest>
{
    public void Validate(ResetRequest request)
    {
        if (!AuthInput.ValidEmail(request.Email) || string.IsNullOrWhiteSpace(request.Token) || string.IsNullOrEmpty(request.Password))
            throw new RuleException("invalid_reset", "This recovery request is invalid or the password does not meet the policy.", 400);
    }
}
