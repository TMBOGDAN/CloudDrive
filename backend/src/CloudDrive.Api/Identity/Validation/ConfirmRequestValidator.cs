using CloudDrive.Api.Validation;
using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Identity;

public sealed class ConfirmRequestValidator : IRequestValidator<ConfirmRequest>
{
    public void Validate(ConfirmRequest request)
    {
        if (request.UserId == Guid.Empty || string.IsNullOrWhiteSpace(request.Token))
            throw new RuleException("invalid_confirmation", "This confirmation link is invalid or expired.", 400);
    }
}
