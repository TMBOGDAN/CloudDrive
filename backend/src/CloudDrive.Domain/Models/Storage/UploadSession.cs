namespace CloudDrive.Domain.Models.Storage;

public sealed class UploadSession
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid DriveId { get; set; }
    public Guid ActorId { get; set; }
    public Guid ParentId { get; set; }
    public Guid? FileId { get; set; }
    public long? BaseRevision { get; set; }
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public long PartSize { get; set; }
    public string? ExpectedHash { get; set; }
    public string ObjectKey { get; set; } = "";
    public string? ProviderUploadId { get; set; }
    public UploadState State { get; set; }
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddHours(24);
    public string IdempotencyKey { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public string? FailureCode { get; set; }
    public Guid? ResultEntryId { get; set; }
    public bool ReservationSettled { get; set; }
}
