using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class MoveRequestValidator : IRequestValidator<MoveRequest>
{
    public void Validate(MoveRequest request) => WorkspaceInput.ParentId(request.DestinationParentId);
}
