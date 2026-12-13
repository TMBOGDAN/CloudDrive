using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class ResolveRequestValidator : IRequestValidator<ResolveRequest>
{
    public void Validate(ResolveRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Token))
            throw new RuleException("invalid_share", "Supply a share link token.", 400);
    }
}
