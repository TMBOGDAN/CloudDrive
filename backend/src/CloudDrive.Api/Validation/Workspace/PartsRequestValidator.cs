using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class PartsRequestValidator : IRequestValidator<PartsRequest>
{
    public void Validate(PartsRequest request)
    {
        if (request.PartNumbers is not { Length: >= 1 and <= 20 } ||
            request.PartNumbers.Distinct().Count() != request.PartNumbers.Length || request.PartNumbers.Any(number => number < 1))
            throw new RuleException("invalid_parts", "Request 1-20 distinct valid part numbers.", 400);
    }
}
