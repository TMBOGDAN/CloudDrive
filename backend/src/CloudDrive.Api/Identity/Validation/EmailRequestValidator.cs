using CloudDrive.Api.Validation;
using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Identity;

public sealed class EmailRequestValidator : IRequestValidator<EmailRequest>
{
    public void Validate(EmailRequest request)
    {
        if (!AuthInput.ValidEmail(request.Email))
            throw new RuleException("invalid_email", "Enter a valid email address up to 256 characters.", 400);
    }
}
