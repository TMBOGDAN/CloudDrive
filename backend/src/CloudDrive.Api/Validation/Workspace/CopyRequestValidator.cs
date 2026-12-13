using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class CopyRequestValidator : IRequestValidator<CopyRequest>
{
    public void Validate(CopyRequest request)
    {
        WorkspaceInput.ParentId(request.DestinationParentId);
        Rules.FileName(request.Name);
    }
}
