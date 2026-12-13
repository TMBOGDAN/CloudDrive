using CloudDrive.Domain.Models.Storage;

namespace CloudDrive.Application;

public interface IUploadRepository
{
    Task<UploadSession> ReserveAsync(Guid actor, UploadRequest request, string key, CancellationToken ct);
    Task<UploadSession> GetAsync(Guid actor, Guid id, CancellationToken ct);
    Task SetProviderIdAsync(Guid id, string providerId, CancellationToken ct);
    Task SealAsync(Guid actor, Guid id, CancellationToken ct);
    Task CancelAsync(Guid actor, Guid id, CancellationToken ct);
}
