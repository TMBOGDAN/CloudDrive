using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class GrantRequestValidator : IRequestValidator<GrantRequest>
{
    public void Validate(GrantRequest request)
    {
        if (request.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new RuleException("invalid_expiry", "Choose an expiry in the future.", 400);
    }
}
