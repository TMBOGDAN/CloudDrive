using CloudDrive.Application;
using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class ShareRequestValidator : IRequestValidator<ShareRequest>
{
    public void Validate(ShareRequest request)
    {
        if (request.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new RuleException("invalid_expiry", "Choose an expiry in the future.", 400);
        var recipients = request.Recipients?.Distinct().ToArray() ?? [];
        if (recipients.Length > 100 || (request.Private && recipients.Length == 0) || recipients.Contains(Guid.Empty))
            throw new RuleException("invalid_recipients", "A private link needs 1-100 valid recipients.", 400);
    }
}
