using CloudDrive.Api.Validation;
using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Identity;

public sealed class ProfileRequestValidator : IRequestValidator<ProfileRequest>
{
    public void Validate(ProfileRequest request)
    {
        if (!AuthInput.ValidDisplayName(request.DisplayName) || request.Theme is not ("Light" or "Dark" or "System"))
            throw new RuleException("invalid_profile", "Invalid profile settings.", 400);
    }
}
