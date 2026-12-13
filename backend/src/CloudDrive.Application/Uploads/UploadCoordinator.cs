using CloudDrive.Domain.Models.Storage;

namespace CloudDrive.Application;

public sealed class UploadCoordinator(IUploadRepository repository, IObjectStore objects)
{
    public async Task<UploadDto> InitiateAsync(Guid actor, UploadRequest request, string key, CancellationToken ct)
    {
        var session = await repository.ReserveAsync(actor, request, key, ct);
        if (session.State == UploadState.Initiating)
        {
            var providerId = session.Size == 0 ? "empty" : await objects.InitiateAsync(session.ObjectKey, ct);
            try { await repository.SetProviderIdAsync(session.Id, providerId, ct); }
            catch { if (providerId != "empty") await objects.AbortAsync(session.ObjectKey, providerId, CancellationToken.None); throw; }
        }
        return await GetAsync(actor, session.Id, ct);
    }
    public async Task<UploadDto> GetAsync(Guid actor, Guid id, CancellationToken ct)
    {
        var s = await repository.GetAsync(actor, id, ct);
        IReadOnlyList<PartReceipt> parts = s.State == UploadState.Uploading && s.Size > 0 && s.ProviderUploadId != null
            ? await objects.PartsAsync(s.ObjectKey, s.ProviderUploadId, ct) : [];
        return new(s.Id, s.State.ToString(), s.Size, s.PartSize, (int)((s.Size + s.PartSize - 1) / s.PartSize), parts,
            s.ExpiresAt, s.ResultEntryId, s.FailureCode);
    }
    public async Task<SignedPart[]> SignAsync(Guid actor, Guid id, int[] numbers, CancellationToken ct)
    {
        var s = await repository.GetAsync(actor, id, ct);
        var count = (s.Size + s.PartSize - 1) / s.PartSize;
        if (s.State != UploadState.Uploading || s.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new Domain.Common.RuleException("upload_not_active", "This upload is no longer active.");
        if (numbers.Length is 0 or > 20 || numbers.Distinct().Count() != numbers.Length || numbers.Any(n => n < 1 || n > count))
            throw new Domain.Common.RuleException("invalid_parts", "Request 1–20 distinct valid part numbers.", 400);
        var result = new List<SignedPart>();
        foreach (var n in numbers)
            result.Add(new(n, await objects.SignPartAsync(s.ObjectKey, s.ProviderUploadId!, n, ct), DateTimeOffset.UtcNow.AddMinutes(5),
                Math.Min(s.PartSize, s.Size - (n - 1) * s.PartSize)));
        return result.ToArray();
    }
}
