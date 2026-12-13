using System.Buffers;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using CloudDrive.Application;
using CloudDrive.Domain.Common;
using CloudDrive.Domain.Models.Files;
using CloudDrive.Domain.Models.Storage;
using CloudDrive.Domain.Models.Versioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CloudDrive.Infrastructure.Persistence;

public sealed class JobProcessor(AppDbContext db, WorkspaceStore workspace, IObjectStore objects,
    IOptions<CloudDrive.Infrastructure.ObjectStorage.StorageOptions> storage, IHostEnvironment environment, ILogger<JobProcessor> logger)
{
    public async Task<bool> RunOneAsync(CancellationToken ct)
    {
        BackgroundJob? job;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            job = await db.Jobs.FromSqlInterpolated($"""
                SELECT * FROM jobs WHERE NOT "Done" AND "AvailableAt" <= {DateTimeOffset.UtcNow}
                  AND ("LeaseUntil" IS NULL OR "LeaseUntil" < {DateTimeOffset.UtcNow})
                ORDER BY "AvailableAt" LIMIT 1 FOR UPDATE SKIP LOCKED
                """).SingleOrDefaultAsync(ct);
            if (job == null) return false;
            job.LeaseToken++; job.Attempts++; job.LeaseUntil = DateTimeOffset.UtcNow.AddMinutes(2);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        }
        var token = job.LeaseToken;
        try
        {
            if (job.Kind == "verify") await VerifyAsync(job, ct);
            else if (job.Kind == "snapshot") await SnapshotAsync(job, ct);
            else if (job.Kind == "purge" && !await PurgeAsync(job, ct)) return true;
            else if (job.Kind == "delete") await objects.DeleteAsync(job.ObjectKey!, ct);
            await db.Jobs.Where(x => x.Id == job.Id && x.LeaseToken == token)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Done, true).SetProperty(x => x.LeaseUntil, (DateTimeOffset?)null), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (RuleException e)
        {
            logger.LogWarning("Job {JobId} rejected: {Code}", job.Id, e.Code);
            await RejectAsync(job, e.Code, ct);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Job {JobId} failed on attempt {Attempt}", job.Id, job.Attempts);
            if (job.Attempts >= 8 && job.Kind is "verify" or "snapshot")
            {
                await RejectAsync(job, "retry_exhausted", ct);
                return true;
            }
            await db.Jobs.Where(x => x.Id == job.Id && x.LeaseToken == token).ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.LeaseUntil, (DateTimeOffset?)null)
                 .SetProperty(x => x.AvailableAt, DateTimeOffset.UtcNow.AddSeconds(Math.Min(600, Math.Pow(2, Math.Min(job.Attempts, 9)))))
                 .SetProperty(x => x.Error, "dependency_failure"), ct);
        }
        return true;
    }

    private async Task HeartbeatAsync(BackgroundJob job, CancellationToken ct)
    {
        var changed = await db.Jobs.Where(x => x.Id == job.Id && x.LeaseToken == job.LeaseToken && !x.Done)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseUntil, DateTimeOffset.UtcNow.AddMinutes(2)), ct);
        if (changed != 1) throw new RuleException("lease_lost", "Job lease was lost.");
    }
    private async Task SnapshotAsync(BackgroundJob job, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var snapshot = await db.Set<DriveSnapshot>().SingleAsync(x => x.Id == job.SubjectId, ct);
        if (snapshot.Ready) return;
        snapshot.BaseSequence = (await db.Drives.AsNoTracking().SingleAsync(x => x.Id == snapshot.DriveId, ct)).Sequence;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH RECURSIVE tree AS (
                SELECT * FROM entries WHERE "DriveId" = {snapshot.DriveId} AND "ParentId" IS NULL AND "DeletedAt" IS NULL AND "PurgeJobId" IS NULL
                UNION ALL SELECT e.* FROM entries e JOIN tree t ON e."ParentId" = t."Id" WHERE e."DeletedAt" IS NULL AND e."PurgeJobId" IS NULL
            ) INSERT INTO snapshot_entries ("SnapshotId", "EntryId", "ParentId", "Name", "Kind", "VersionId", "Size", "Revision")
              SELECT {snapshot.Id}, t."Id", t."ParentId", t."Name", t."Kind", t."CurrentVersionId", v."Size", t."Revision"
              FROM tree t LEFT JOIN versions v ON v."Id" = t."CurrentVersionId"
            """, ct);
        snapshot.Ready = true; await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
    private async Task VerifyAsync(BackgroundJob job, CancellationToken ct)
    {
        var s = await db.Uploads.AsNoTracking().SingleAsync(x => x.Id == job.SubjectId, ct);
        if (s.State == UploadState.Ready || s.State is UploadState.Aborted or UploadState.AbortPending or UploadState.Rejected) return;
        if (s.ExpiresAt <= DateTimeOffset.UtcNow) throw new RuleException("upload_expired", "Upload expired.");
        var length = await objects.LengthAsync(s.ObjectKey, ct);
        if (length == null)
        {
            if (s.Size == 0) await objects.PutEmptyAsync(s.ObjectKey, ct);
            else
            {
                var parts = await objects.PartsAsync(s.ObjectKey, s.ProviderUploadId!, ct);
                PartLayout.Validate(s.Size, s.PartSize, parts);
                await objects.CompleteAsync(s.ObjectKey, s.ProviderUploadId!, parts, ct);
            }
        }
        await db.Uploads.Where(x => x.Id == s.Id && x.State == UploadState.Completing)
            .ExecuteUpdateAsync(q => q.SetProperty(x => x.State, UploadState.Verifying), ct);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024); long total = 0;
        var signature = new byte[16]; int prefix = 0;
        var lastHeartbeat = DateTimeOffset.UtcNow;
        try
        {
            await using var stream = await objects.ReadAsync(s.ObjectKey, null, null, ct);
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
            {
                if (prefix < signature.Length) { var n = Math.Min(read, signature.Length - prefix); buffer.AsSpan(0, n).CopyTo(signature.AsSpan(prefix)); prefix += n; }
                total += read; if (total > s.Size) throw new RuleException("length_mismatch", "File length differs from the reservation.");
                sha.AppendData(buffer, 0, read);
                if (DateTimeOffset.UtcNow - lastHeartbeat > TimeSpan.FromSeconds(20)) { await HeartbeatAsync(job, ct); lastHeartbeat = DateTimeOffset.UtcNow; }
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        var hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        if (total != s.Size || s.ExpectedHash != null && s.ExpectedHash != hash) throw new RuleException("integrity_mismatch", "File integrity validation failed.");
        await ScanAsync(s.ObjectKey, job, ct);
        var mediaType = signature.AsSpan(0, prefix).StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? "image/png"
            : prefix >= 3 && signature[0] == 255 && signature[1] == 216 && signature[2] == 255 ? "image/jpeg"
            : prefix >= 5 && Encoding.ASCII.GetString(signature, 0, 5) == "%PDF-" ? "application/pdf" : "application/octet-stream";
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await db.Drives.FromSqlInterpolated($"SELECT * FROM drives WHERE \"Id\" = {s.DriveId} FOR UPDATE").SingleAsync(ct);
        var liveJob = await db.Jobs.FromSqlInterpolated($"SELECT * FROM jobs WHERE \"Id\" = {job.Id} FOR UPDATE").SingleAsync(ct);
        if (liveJob.LeaseToken != job.LeaseToken || liveJob.LeaseUntil <= DateTimeOffset.UtcNow) throw new RuleException("lease_lost", "Job lease expired.");
        s = await db.Uploads.SingleAsync(x => x.Id == s.Id, ct);
        if (s.State != UploadState.Verifying || s.ExpiresAt <= DateTimeOffset.UtcNow) return;
        await workspace.RequireAsync(s.ActorId, s.ParentId, true, ct);
        if (!await db.Users.AnyAsync(x => x.Id == s.ActorId && !x.Disabled, ct)) throw WorkspaceStore.Missing();
        Entry entry;
        if (s.FileId.HasValue)
        {
            var before = await workspace.RequireAsync(s.ActorId, s.FileId.Value, true, ct);
            if (before.Revision != s.BaseRevision) throw new RuleException("revision_conflict", "The file changed during upload.");
            entry = await db.Entries.SingleAsync(x => x.Id == before.Id, ct);
        }
        else
        {
            var normalized = Rules.Normalize(s.Name);
            if (await db.Entries.AnyAsync(e => e.ParentId == s.ParentId && e.NormalizedName == normalized && e.DeletedAt == null, ct))
                throw new RuleException("name_conflict", "An item with that name already exists.");
            entry = new Entry { DriveId = drive.Id, ParentId = s.ParentId, Kind = EntryKind.File, Name = s.Name, NormalizedName = normalized };
            db.Entries.Add(entry);
        }
        var obj = await db.Objects.SingleOrDefaultAsync(x => x.DriveId == drive.Id && x.Sha256 == hash && x.Size == total && !x.Deleting, ct);
        if (obj == null) { obj = new StoredObject { DriveId = drive.Id, Key = s.ObjectKey, Size = total, Sha256 = hash, MediaType = mediaType }; db.Objects.Add(obj); }
        else db.Jobs.Add(new() { Kind = "delete", SubjectId = s.Id, ObjectKey = s.ObjectKey });
        var number = (await db.Versions.Where(v => v.FileId == entry.Id).MaxAsync(v => (long?)v.Number, ct) ?? 0) + 1;
        var version = new FileVersion { FileId = entry.Id, ObjectId = obj.Id, Number = number, Size = total, CreatedBy = s.ActorId };
        db.Versions.Add(version); entry.CurrentVersionId = version.Id; entry.Revision++; entry.UpdatedAt = DateTimeOffset.UtcNow;
        drive.ReservedBytes -= s.Size; drive.UsedBytes += s.Size; drive.Sequence++; drive.Revision++;
        s.ReservationSettled = true; s.State = UploadState.Ready; s.ResultEntryId = entry.Id;
        db.Changes.Add(new() { DriveId = drive.Id, Sequence = drive.Sequence, EntryId = entry.Id, Revision = entry.Revision, Operation = "file.published" });
        db.Audits.Add(new() { ActorId = s.ActorId, DriveId = drive.Id, EntryId = entry.Id, Action = "file.published" });
        db.Notifications.Add(new() { UserId = s.ActorId, EntryId = entry.Id, Message = $"{entry.Name} is ready" });
        liveJob.Done = true;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
    private async Task ScanAsync(string key, BackgroundJob job, CancellationToken ct)
    {
        var o = storage.Value;
        if (string.IsNullOrEmpty(o.ScannerHost))
        {
            if (environment.IsDevelopment() && o.AllowUnscannedDevelopment) return;
            throw new InvalidOperationException("A malware scanner is required outside explicit development mode.");
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromHours(2));
        using var tcp = new TcpClient(); await tcp.ConnectAsync(o.ScannerHost, o.ScannerPort, timeout.Token);
        await using var network = tcp.GetStream(); await network.WriteAsync("zINSTREAM\0"u8.ToArray(), timeout.Token);
        await using var content = await objects.ReadAsync(key, null, null, timeout.Token);
        var data = new byte[64 * 1024]; var header = new byte[4]; int n; var last = DateTimeOffset.UtcNow;
        while ((n = await content.ReadAsync(data, timeout.Token)) > 0)
        {
            BinaryPrimitives.WriteUInt32BigEndian(header, (uint)n);
            await network.WriteAsync(header, timeout.Token); await network.WriteAsync(data.AsMemory(0, n), timeout.Token);
            if (DateTimeOffset.UtcNow - last > TimeSpan.FromSeconds(20)) { await HeartbeatAsync(job, ct); last = DateTimeOffset.UtcNow; }
        }
        await network.WriteAsync(new byte[4], timeout.Token);
        var response = new byte[4096]; var count = await network.ReadAsync(response, timeout.Token);
        var message = Encoding.UTF8.GetString(response, 0, count).TrimEnd('\0', '\n');
        if (!message.EndsWith(": OK", StringComparison.Ordinal)) throw new RuleException("scan_rejected", "File scanning did not return a clean result.");
    }
    private async Task RejectAsync(BackgroundJob job, string code, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await db.Jobs.Where(x => x.Id == job.Id && x.LeaseToken == job.LeaseToken).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Done, true).SetProperty(x => x.Error, code), ct);
        if (job.Kind == "verify" && code != "lease_lost")
            await db.Uploads.Where(x => x.Id == job.SubjectId && (x.State == UploadState.Verifying || x.State == UploadState.Completing))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, UploadState.Rejected).SetProperty(x => x.FailureCode, code), ct);
    }
    public async Task SweepAsync(CancellationToken ct)
    {
        await db.Set<DriveSnapshot>().Where(x => x.ExpiresAt <= DateTimeOffset.UtcNow).ExecuteDeleteAsync(ct);
        // State is durable; failed external cleanup is retried on the next sweep.
        await db.Uploads.Where(x => x.ExpiresAt <= DateTimeOffset.UtcNow && !x.ReservationSettled && x.State != UploadState.Ready)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, UploadState.AbortPending), ct);
        var stale = await db.Uploads.AsNoTracking().Where(x => x.State == UploadState.AbortPending || x.State == UploadState.Rejected).Take(20).ToListAsync(ct);
        foreach (var upload in stale)
        {
            if (upload.ProviderUploadId is not null and not "empty") await objects.AbortAsync(upload.ObjectKey, upload.ProviderUploadId, ct);
            await objects.DeleteAsync(upload.ObjectKey, ct);
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var d = await db.Drives.FromSqlInterpolated($"SELECT * FROM drives WHERE \"Id\" = {upload.DriveId} FOR UPDATE").SingleAsync(ct);
            var s = await db.Uploads.SingleAsync(x => x.Id == upload.Id, ct);
            if (s.State == UploadState.Ready) continue;
            if (!s.ReservationSettled) { d.ReservedBytes -= s.Size; s.ReservationSettled = true; }
            s.State = UploadState.Aborted;
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        }
        db.ChangeTracker.Clear();
        var candidates = await db.Objects.AsNoTracking().Where(o => !db.Versions.Any(v => v.ObjectId == o.Id)).Take(20).ToListAsync(ct);
        foreach (var candidate in candidates)
        {
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                await db.Drives.FromSqlInterpolated($"SELECT * FROM drives WHERE \"Id\" = {candidate.DriveId} FOR UPDATE").SingleAsync(ct);
                if (await db.Versions.AnyAsync(v => v.ObjectId == candidate.Id, ct)) continue;
                await db.Objects.Where(o => o.Id == candidate.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.Deleting, true), ct);
                await tx.CommitAsync(ct);
            }
            await objects.DeleteAsync(candidate.Key, ct);
            await db.Objects.Where(o => o.Id == candidate.Id && o.Deleting).ExecuteDeleteAsync(ct);
        }
    }
    private async Task<bool> PurgeAsync(BackgroundJob job, CancellationToken ct)
    {
        var root = await db.Entries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == job.SubjectId, ct);
        if (root == null) return true;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await db.Drives.FromSqlInterpolated($"SELECT * FROM drives WHERE \"Id\" = {root.DriveId} FOR UPDATE").SingleAsync(ct);
        var leaves = await db.Entries.FromSqlInterpolated($"""
            WITH RECURSIVE tree AS (
                SELECT * FROM entries WHERE "Id" = {root.Id}
                UNION ALL SELECT e.* FROM entries e JOIN tree t ON e."ParentId" = t."Id"
            ) SELECT t.* FROM tree t WHERE NOT EXISTS (SELECT 1 FROM entries c WHERE c."ParentId" = t."Id") LIMIT 100
            """).ToListAsync(ct);
        foreach (var leaf in leaves)
        {
            var active = await db.Uploads.Where(s => s.ParentId == leaf.Id && !s.ReservationSettled).ToListAsync(ct);
            foreach (var upload in active) upload.State = UploadState.AbortPending;
            if (active.Count > 0) continue;
            var versions = await db.Versions.Where(v => v.FileId == leaf.Id).ToListAsync(ct);
            drive.UsedBytes -= versions.Sum(v => v.Size); db.Versions.RemoveRange(versions);
            db.Entries.Remove(leaf); drive.Sequence++;
            db.Changes.Add(new() { DriveId = drive.Id, Sequence = drive.Sequence, EntryId = leaf.Id, Revision = leaf.Revision + 1, Operation = "entry.deleted" });
        }
        await db.SaveChangesAsync(ct);
        var remaining = await db.Entries.AnyAsync(e => e.Id == root.Id, ct);
        if (remaining)
        {
            // Same durable job, more bounded work; don't let the caller mark it done.
            await db.Jobs.Where(x => x.Id == job.Id && x.LeaseToken == job.LeaseToken).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.AvailableAt, DateTimeOffset.UtcNow.AddSeconds(3)).SetProperty(x => x.LeaseUntil, (DateTimeOffset?)null), ct);
        }
        await tx.CommitAsync(ct);
        return !remaining;
    }
}
