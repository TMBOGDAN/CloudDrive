namespace CloudDrive.Application;

public interface IObjectStore
{
    Task<string> InitiateAsync(string key, CancellationToken ct);
    Task<string> SignPartAsync(string key, string uploadId, int number, CancellationToken ct);
    Task<IReadOnlyList<PartReceipt>> PartsAsync(string key, string uploadId, CancellationToken ct);
    Task<PartReceipt> PutPartAsync(string key, string uploadId, int number, Stream body, long length, CancellationToken ct);
    Task CompleteAsync(string key, string uploadId, IReadOnlyList<PartReceipt> parts, CancellationToken ct);
    Task PutEmptyAsync(string key, CancellationToken ct);
    Task<long?> LengthAsync(string key, CancellationToken ct);
    Task<Stream> ReadAsync(string key, long? start, long? end, CancellationToken ct);
    Task AbortAsync(string key, string uploadId, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
}
