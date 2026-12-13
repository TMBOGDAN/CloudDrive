using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class RestoreRequestValidator : IRequestValidator<RestoreRequest>
{
    public void Validate(RestoreRequest request)
    {
        if (request.DestinationParentId.HasValue) WorkspaceInput.ParentId(request.DestinationParentId.Value);
        if (request.Name is not null) Rules.FileName(request.Name);
    }
}
