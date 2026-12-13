using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class RenameRequestValidator : IRequestValidator<RenameRequest>
{
    public void Validate(RenameRequest request) => Rules.FileName(request.Name);
}
