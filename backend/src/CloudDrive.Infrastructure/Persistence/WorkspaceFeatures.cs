using System.Security.Cryptography;
using System.Text;
using CloudDrive.Application;
using CloudDrive.Domain.Common;
using CloudDrive.Domain.Models.Files;
using CloudDrive.Domain.Models.Permissions;
using CloudDrive.Domain.Models.Sharing;
using CloudDrive.Domain.Models.Storage;
using CloudDrive.Domain.Models.Versioning;
using Microsoft.EntityFrameworkCore;

namespace CloudDrive.Infrastructure.Persistence;

public sealed partial class WorkspaceStore
{
    public async Task SetMetadataAsync(Guid actor, Guid id, long? revision, Dictionary<string, string> values, CancellationToken ct)
    {
        if (values.Count > 32 || values.Any(x => x.Key.Length is 0 or > 64 || x.Value is null || x.Value.Length > 1024 || x.Key.Any(char.IsControl)))
            throw new RuleException("invalid_metadata", "Use up to 32 properties, with keys up to 64 and values up to 1024 characters.", 400);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await LockForAsync(actor, id, true, ct); var e = await db.Entries.SingleAsync(x => x.Id == id, ct);
        Rules.Revision(e.Revision, revision);
        await db.Set<EntryMetadata>().Where(x => x.EntryId == id).ExecuteDeleteAsync(ct);
        db.Set<EntryMetadata>().AddRange(values.Select(x => new EntryMetadata { EntryId = id, Key = x.Key, Value = x.Value }));
        e.Revision++; Change(drive, e, actor, "metadata.updated"); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
    public async Task<object> AncestorsAsync(Guid actor, Guid id, CancellationToken ct)
    {
        var chain = new List<object>(); var entry = await RequireAsync(actor, id, false, ct);
        while (true)
        {
            chain.Add(new { entry.Id, entry.Name });
            if (entry.ParentId == null) break;
            try { entry = await RequireAsync(actor, entry.ParentId.Value, false, ct); }
            catch (RuleException e) when (e.Status == 404) { break; }
        }
        chain.Reverse(); return chain;
    }
    public async Task<EntryPage> SharedWithMeAsync(Guid actor, CancellationToken ct)
    {
        var ids = db.Grants.Where(g => g.UserId == actor && (g.ExpiresAt == null || g.ExpiresAt > DateTimeOffset.UtcNow)).Select(g => g.EntryId);
        var entries = await Visible(actor).Where(e => ids.Contains(e.Id)).OrderBy(e => e.Id).Take(200).ToListAsync(ct);
        var dtos = new List<EntryDto>(); foreach (var e in entries) dtos.Add(await DtoAsync(actor, e, ct));
        return new(dtos, null);
    }
    public async Task<object> VersionsAsync(Guid actor, Guid id, CancellationToken ct)
    {
        var e = await RequireAsync(actor, id, false, ct);
        if (!await IsOwnerAsync(actor, e.DriveId, ct)) throw Missing();
        return await db.Versions.AsNoTracking().Where(v => v.FileId == id).OrderByDescending(v => v.Number)
            .Select(v => new { v.Id, v.Number, SizeBytes = v.Size, v.CreatedAt, IsCurrent = v.Id == e.CurrentVersionId }).Take(200).ToListAsync(ct);
    }
    public async Task RestoreVersionAsync(Guid actor, Guid id, Guid versionId, long? revision, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await LockForAsync(actor, id, true, ct);
        if (drive.OwnerId != actor) throw Missing();
        var e = await db.Entries.SingleAsync(x => x.Id == id, ct); Rules.Revision(e.Revision, revision);
        var v = await db.Versions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == versionId && x.FileId == id, ct) ?? throw Missing();
        Rules.Reserve(drive.UsedBytes, drive.ReservedBytes, drive.QuotaBytes, v.Size);
        var newVersion = new FileVersion { FileId = id, ObjectId = v.ObjectId, Size = v.Size, CreatedBy = actor,
            Number = await db.Versions.Where(x => x.FileId == id).MaxAsync(x => x.Number, ct) + 1 };
        db.Versions.Add(newVersion); e.CurrentVersionId = newVersion.Id; e.Revision++; e.UpdatedAt = DateTimeOffset.UtcNow;
        drive.UsedBytes += v.Size; Change(drive, e, actor, "version.restored");
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
    public async Task DeleteVersionAsync(Guid actor, Guid id, Guid versionId, long? revision, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await LockForAsync(actor, id, true, ct); if (drive.OwnerId != actor) throw Missing();
        var e = await db.Entries.SingleAsync(x => x.Id == id, ct); Rules.Revision(e.Revision, revision);
        if (e.CurrentVersionId == versionId) throw new RuleException("current_version", "The current version cannot be deleted.");
        var v = await db.Versions.SingleOrDefaultAsync(x => x.Id == versionId && x.FileId == id, ct) ?? throw Missing();
        drive.UsedBytes -= v.Size; db.Versions.Remove(v); e.Revision++; Change(drive, e, actor, "version.deleted");
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
    public async Task<EntryDto> CopyAsync(Guid actor, Guid sourceId, Guid parentId, string name, CancellationToken ct)
    {
        // Same-drive copies reuse only already verified objects; no object I/O inside transaction.
        var source = await RequireAsync(actor, sourceId, false, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await LockForAsync(actor, parentId, true, ct);
        source = await RequireAsync(actor, sourceId, false, ct);
        var parent = await RequireAsync(actor, parentId, true, ct);
        if (source.Kind != EntryKind.File || parent.Kind != EntryKind.Folder || source.DriveId != drive.Id)
            throw new RuleException("copy_scope", "Select a file and a destination folder in the same drive.", 400);
        await CheckDepthAsync(parentId, null, ct);
        var v = await db.Versions.AsNoTracking().SingleAsync(x => x.Id == source.CurrentVersionId, ct);
        Rules.Reserve(drive.UsedBytes, drive.ReservedBytes, drive.QuotaBytes, v.Size);
        var e = new Entry { DriveId = drive.Id, ParentId = parentId, Kind = EntryKind.File, Name = Rules.FileName(name), NormalizedName = Rules.Normalize(name) };
        var copy = new FileVersion { FileId = e.Id, ObjectId = v.ObjectId, Size = v.Size, Number = 1, CreatedBy = actor };
        e.CurrentVersionId = copy.Id; db.Entries.Add(e); db.Versions.Add(copy); drive.UsedBytes += v.Size;
        Change(drive, e, actor, "file.copied"); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return await DtoAsync(actor, e, ct);
    }
    public async Task SetGrantAsync(Guid actor, Guid id, Guid userId, bool editor, bool inherit, DateTimeOffset? expiresAt, long? revision, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await LockForAsync(actor, id, true, ct); if (drive.OwnerId != actor) throw Missing();
        var e = await db.Entries.SingleAsync(x => x.Id == id, ct); Rules.Revision(e.Revision, revision);
        if (e.ParentId == null || !await db.Users.AnyAsync(x => x.Id == userId && !x.Disabled, ct)) throw Missing();
        var grant = await db.Grants.FindAsync([id, userId], ct);
        if (grant == null) { grant = new ResourceGrant { EntryId = id, UserId = userId }; db.Grants.Add(grant); }
        grant.Editor = editor; grant.Inherit = inherit; grant.ExpiresAt = expiresAt;
        e.Revision++; Change(drive, e, actor, "grant.updated"); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
    public async Task RevokeGrantAsync(Guid actor, Guid id, Guid userId, long? revision, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await LockForAsync(actor, id, true, ct); if (drive.OwnerId != actor) throw Missing();
        var e = await db.Entries.SingleAsync(x => x.Id == id, ct); Rules.Revision(e.Revision, revision);
        await db.Grants.Where(x => x.EntryId == id && x.UserId == userId).ExecuteDeleteAsync(ct);
        e.Revision++; Change(drive, e, actor, "grant.revoked"); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
    public async Task<object> GrantsAsync(Guid actor, Guid id, CancellationToken ct)
    {
        var e = await RequireAsync(actor, id, false, ct); if (!await IsOwnerAsync(actor, e.DriveId, ct)) throw Missing();
        return await (from grant in db.Grants.AsNoTracking() join user in db.Users on grant.UserId equals user.Id
            where grant.EntryId == id select new { grant.UserId, user.DisplayName, user.Email, grant.Editor, grant.Inherit, grant.ExpiresAt }).ToListAsync(ct);
    }
    public static string TokenHash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    public async Task<ShareCreated> CreateShareAsync(Guid actor, Guid id, ShareRequest request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await LockForAsync(actor, id, true, ct); if (drive.OwnerId != actor) throw Missing();
        var e = await RequireAsync(actor, id, false, ct);
        if (e.ParentId == null) throw new RuleException("root_protected", "Share an individual folder instead of the drive root.");
        if (request.ExpiresAt <= DateTimeOffset.UtcNow) throw new RuleException("invalid_expiry", "Choose an expiry in the future.", 400);
        var recipients = request.Recipients?.Distinct().ToArray() ?? [];
        if (recipients.Length > 100 || (request.Private && recipients.Length == 0)) throw new RuleException("invalid_recipients", "A private link needs 1–100 recipients.", 400);
        if (await db.Users.CountAsync(x => recipients.Contains(x.Id) && !x.Disabled, ct) != recipients.Length) throw Missing();
        var raw = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var share = new ShareLink { EntryId = id, TokenHash = TokenHash(raw), Private = request.Private, ExpiresAt = request.ExpiresAt };
        db.Shares.Add(share); db.Recipients.AddRange(recipients.Select(user => new ShareRecipient { ShareId = share.Id, UserId = user }));
        Change(drive, e, actor, "share.created"); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return new(share.Id, raw, share.ExpiresAt);
    }
    public async Task<object> SharesAsync(Guid actor, Guid id, CancellationToken ct)
    {
        var e = await RequireAsync(actor, id, false, ct); if (!await IsOwnerAsync(actor, e.DriveId, ct)) throw Missing();
        return await db.Shares.Where(x => x.EntryId == id).Select(x => new { x.Id, x.Private, x.ExpiresAt, x.RevokedAt, x.Revision }).ToListAsync(ct);
    }
    public async Task RevokeShareAsync(Guid actor, Guid id, CancellationToken ct)
    {
        var share = await db.Shares.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw Missing();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await LockForAsync(actor, share.EntryId, true, ct); if (drive.OwnerId != actor) throw Missing();
        await db.Shares.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow).SetProperty(x => x.Revision, x => x.Revision + 1), ct);
        await tx.CommitAsync(ct);
    }
    public async Task<SharedAccess> ResolveShareAsync(string token, Guid? actor, CancellationToken ct)
    {
        if (token.Length != 64) throw Missing();
        var hash = TokenHash(token);
        var share = await db.Shares.AsNoTracking().SingleOrDefaultAsync(x => x.TokenHash == hash, ct) ?? throw Missing();
        await ValidateShareAsync(share, actor, ct);
        var e = await db.Entries.AsNoTracking().SingleAsync(x => x.Id == share.EntryId, ct);
        return new(share.Id, e.Id, e.Name, e.Kind == EntryKind.Folder);
    }
    private async Task ValidateShareAsync(ShareLink s, Guid? actor, CancellationToken ct)
    {
        if (s.RevokedAt != null || s.ExpiresAt <= DateTimeOffset.UtcNow) throw Missing();
        if (s.Private && (!actor.HasValue || !await db.Recipients.AnyAsync(x => x.ShareId == s.Id && x.UserId == actor.Value, ct))) throw Missing();
        var e = await db.Entries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == s.EntryId, ct) ?? throw Missing();
        var drive = await db.Drives.AsNoTracking().SingleAsync(x => x.Id == e.DriveId, ct);
        if (await db.Users.AnyAsync(x => x.Id == drive.OwnerId && x.Disabled, ct)) throw Missing();
        await RequireAsync(drive.OwnerId, e.Id, false, ct);
    }
    public async Task<Entry> SharedEntryAsync(Guid shareId, Guid rootId, Guid entryId, Guid? actor, CancellationToken ct)
    {
        var s = await db.Shares.AsNoTracking().SingleOrDefaultAsync(x => x.Id == shareId && x.EntryId == rootId, ct) ?? throw Missing();
        await ValidateShareAsync(s, actor, ct);
        var e = await db.Entries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == entryId, ct) ?? throw Missing();
        var current = e; var found = false;
        for (int depth = 0; depth < 128; depth++)
        {
            if (current.DeletedAt != null || current.PurgeJobId != null) throw Missing();
            if (current.Id == rootId) { found = true; break; }
            if (current.ParentId == null) break;
            current = await db.Entries.AsNoTracking().SingleAsync(x => x.Id == current.ParentId, ct);
        }
        if (!found) throw Missing();
        return e;
    }
    public async Task<ContentDescriptor> SharedContentAsync(Guid shareId, Guid rootId, Guid id, Guid? actor, CancellationToken ct) =>
        await DescriptorAsync(await SharedEntryAsync(shareId, rootId, id, actor, ct), null, ct);
    public async Task<object> SharedChildrenAsync(Guid shareId, Guid rootId, Guid id, Guid? actor, CancellationToken ct)
    {
        var e = await SharedEntryAsync(shareId, rootId, id, actor, ct);
        if (e.Kind != EntryKind.Folder) throw Missing();
        return await db.Entries.AsNoTracking().Where(x => x.ParentId == id && x.DeletedAt == null && x.PurgeJobId == null)
            .OrderBy(x => x.NormalizedName).Take(200).Select(x => new { x.Id, x.Name, Kind = x.Kind.ToString(), x.Revision }).ToListAsync(ct);
    }
    public async Task<Guid> PurgeAsync(Guid actor, Guid id, long? revision, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await LockForAsync(actor, id, true, ct, true); if (drive.OwnerId != actor) throw Missing();
        var e = await db.Entries.SingleAsync(x => x.Id == id, ct); Rules.Revision(e.Revision, revision);
        if (e.ParentId == null || e.DeletedAt == null) throw new RuleException("trash_required", "Move the item to Trash before permanent deletion.");
        if (e.PurgeJobId != null) return e.PurgeJobId.Value;
        var job = new BackgroundJob { Kind = "purge", SubjectId = id }; db.Jobs.Add(job); e.PurgeJobId = job.Id; e.Revision++;
        Change(drive, e, actor, "purge.requested"); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return job.Id;
    }
}
