using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

internal static class WorkspaceInput
{
    public static void ParentId(Guid id)
    {
        if (id == Guid.Empty)
            throw new RuleException("invalid_destination", "Choose a destination folder.", 400);
    }
}
