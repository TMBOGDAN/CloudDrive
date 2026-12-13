using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class QuotaRequestValidator : IRequestValidator<QuotaRequest>
{
    public void Validate(QuotaRequest request)
    {
        if (request.QuotaBytes < 0)
            throw new RuleException("invalid_quota", "Storage quota cannot be negative.", 400);
    }
}
