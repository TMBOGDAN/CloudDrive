using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class MetadataRequestValidator : IRequestValidator<Dictionary<string, string>>
{
    public void Validate(Dictionary<string, string> request)
    {
        if (request.Count > 32 || request.Any(pair => pair.Key.Length is 0 or > 64 || pair.Key.Any(char.IsControl) ||
            pair.Value is null || pair.Value.Length > 1024))
            throw new RuleException("invalid_metadata", "Use up to 32 properties, with keys up to 64 and values up to 1024 characters.", 400);
    }
}
