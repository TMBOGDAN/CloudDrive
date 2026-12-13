using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class FolderRequestValidator : IRequestValidator<FolderRequest>
{
    public void Validate(FolderRequest request)
    {
        WorkspaceInput.ParentId(request.ParentId);
        Rules.FileName(request.Name);
    }
}
