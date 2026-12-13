using CloudDrive.Application;
using CloudDrive.Domain.Common;

namespace CloudDrive.Api.Validation;

public sealed class UploadRequestValidator : IRequestValidator<UploadRequest>
{
    public void Validate(UploadRequest request)
    {
        WorkspaceInput.ParentId(request.ParentId);
        Rules.FileName(request.Name);
        Rules.PartSize(request.SizeBytes);
        if (request.Sha256 is not null && (request.Sha256.Length != 64 || !request.Sha256.All(Uri.IsHexDigit)))
            throw new RuleException("invalid_hash", "SHA-256 must contain 64 hexadecimal characters.", 400);
        if (request.TargetFileId == Guid.Empty)
            throw new RuleException("invalid_target", "Choose a valid target file.", 400);
    }
}
