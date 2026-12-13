using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudDrive.Application;
using CloudDrive.Domain.Common;
using CloudDrive.Domain.Models.Files;
using CloudDrive.Domain.Models.Storage;
using CloudDrive.Domain.Models.Versioning;
using CloudDrive.Domain.Models.Audit;
using CloudDrive.Domain.Models.Sharing;
using CloudDrive.Domain.Models.Permissions;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;

namespace CloudDrive.Infrastructure.Persistence;

public sealed partial class WorkspaceStore(AppDbContext db, IDataProtectionProvider? protection = null) : IUploadRepository
{
    private readonly IDataProtector cursors = (protection ?? new EphemeralDataProtectionProvider()).CreateProtector("CloudDrive.Cursors.v1");
    private sealed record ListCursor(string Scope, Guid Id, string Name, DateTimeOffset UpdatedAt, long Size);
    public static RuleException Missing() => new("not_found", "The requested resource is unavailable.", 404);

    // Permission inheritance and effective trash are computed before pagination or projection.
    private IQueryable<Entry> Visible(Guid actor, bool edit = false, bool trash = false) => db.Entries.FromSqlInterpolated($"""
        WITH RECURSIVE visible AS (
          SELECT e."Id", e."DriveId", (e."DeletedAt" IS NOT NULL OR e."PurgeJobId" IS NOT NULL) AS dead,
            d."OwnerId" = {actor} AS owner,
            d."OwnerId" = {actor} AS readable, d."OwnerId" = {actor} AS writable,
            d."OwnerId" = {actor} AS inherited_read, d."OwnerId" = {actor} AS inherited_write
          FROM entries e JOIN drives d ON d."Id" = e."DriveId" WHERE e."ParentId" IS NULL
          UNION ALL
          SELECT c."Id", c."DriveId", p.dead OR c."DeletedAt" IS NOT NULL OR c."PurgeJobId" IS NOT NULL,
            p.owner, p.inherited_read OR g."UserId" IS NOT NULL,
            p.inherited_write OR COALESCE(g."Editor", false),
            p.inherited_read OR (g."UserId" IS NOT NULL AND g."Inherit"),
            p.inherited_write OR (COALESCE(g."Editor", false) AND g."Inherit")
          FROM entries c JOIN visible p ON c."ParentId" = p."Id"
          LEFT JOIN grants g ON g."EntryId" = c."Id" AND g."UserId" = {actor}
            AND (g."ExpiresAt" IS NULL OR g."ExpiresAt" > CURRENT_TIMESTAMP)
        )
        SELECT e.* FROM entries e JOIN visible v ON v."Id" = e."Id"
        WHERE (CASE WHEN {edit} THEN v.writable ELSE v.readable END)
          AND (CASE WHEN {trash} THEN v.owner ELSE NOT v.dead END)
        """).AsNoTracking();

    public async Task<Drive> OwnDriveAsync(Guid actor, CancellationToken ct) =>
        await db.Drives.AsNoTracking().SingleAsync(d => d.OwnerId == actor, ct);

    private async Task<Drive> LockDriveAsync(Guid id, CancellationToken ct) =>
        await db.Drives.FromSqlInterpolated($"SELECT * FROM drives WHERE \"Id\" = {id} FOR UPDATE").SingleAsync(ct);

    public async Task<Entry> RequireAsync(Guid actor, Guid id, bool edit, CancellationToken ct, bool trash = false) =>
        await Visible(actor, edit, trash).SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw Missing();

    private async Task<Drive> LockForAsync(Guid actor, Guid id, bool edit, CancellationToken ct, bool trash = false)
    {
        var e = await db.Entries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw Missing();
        var drive = await LockDriveAsync(e.DriveId, ct);
        await RequireAsync(actor, id, edit, ct, trash);
        return drive;
    }

    private async Task<bool> IsOwnerAsync(Guid actor, Guid drive, CancellationToken ct) =>
        await db.Drives.AnyAsync(x => x.Id == drive && x.OwnerId == actor, ct);

    private void Change(Drive drive, Entry entry, Guid actor, string operation)
    {
        drive.Sequence++; drive.Revision++;
        db.Changes.Add(new() { DriveId = drive.Id, Sequence = drive.Sequence, EntryId = entry.Id, Operation = operation, Revision = entry.Revision });
        db.Audits.Add(new() { ActorId = actor, DriveId = drive.Id, EntryId = entry.Id, Action = operation });
    }

    public async Task<EntryDto> DtoAsync(Guid actor, Entry e, CancellationToken ct)
    {
        var owner = await IsOwnerAsync(actor, e.DriveId, ct);
        var version = e.CurrentVersionId is null ? null : await db.Versions.AsNoTracking().SingleAsync(x => x.Id == e.CurrentVersionId, ct);
        var obj = version is null ? null : await db.Objects.AsNoTracking().SingleAsync(x => x.Id == version.ObjectId, ct);
        var edit = owner || await Visible(actor, true).AnyAsync(x => x.Id == e.Id, ct);
        return new(e.Id, e.DriveId, e.ParentId, e.Kind.ToString(), e.Name, version?.Size, obj?.MediaType, e.Revision, e.UpdatedAt, edit, owner);
    }
    public async Task<EntryDto> GetEntryAsync(Guid actor, Guid id, CancellationToken ct) => await DtoAsync(actor, await RequireAsync(actor, id, false, ct), ct);

    public async Task<EntryPage> ListAsync(Guid actor, Guid? parent, string? search, bool trash, int limit, string? cursor, CancellationToken ct, string sort = "name", string? kind = null)
    {
        limit = Math.Clamp(limit, 1, 200);
        var q = Visible(actor, trash: trash);
        if (sort is not ("name" or "-updatedAt" or "size")) throw new RuleException("invalid_sort", "Supported sorts are name, -updatedAt and size.", 400);
        if (kind != null)
        {
            if (!Enum.TryParse<EntryKind>(kind, out var filterKind)) throw new RuleException("invalid_kind", "Choose File or Folder.", 400);
            q = q.Where(x => x.Kind == filterKind);
        }
        if (trash) q = q.Where(x => x.DeletedAt != null && x.PurgeJobId == null);
        else if (parent.HasValue) { await RequireAsync(actor, parent.Value, false, ct); q = q.Where(e => e.ParentId == parent); }
        else if (string.IsNullOrWhiteSpace(search)) q = q.Where(e => e.ParentId == null);
        if (!string.IsNullOrWhiteSpace(search))
        {
            if (search.Length > 200) throw new RuleException("invalid_search", "Search must be at most 200 characters.", 400);
            var term = search.Trim().ToUpperInvariant(); q = q.Where(e => e.NormalizedName.Contains(term));
        }
        var scope = WorkspaceStore.TokenHash(JsonSerializer.Serialize(new { actor, parent, search, trash, sort, kind }));
        ListCursor? after = null;
        if (cursor != null)
        {
            try { after = JsonSerializer.Deserialize<ListCursor>(cursors.Unprotect(cursor)); }
            catch (Exception e) when (e is CryptographicException or JsonException) { throw new RuleException("invalid_cursor", "Invalid page cursor.", 400); }
            if (after?.Scope != scope) throw new RuleException("invalid_cursor", "This cursor belongs to a different query.", 400);
        }
        var sorted = q.Select(e => new { Entry = e, Size = db.Versions.Where(v => v.Id == e.CurrentVersionId).Select(v => (long?)v.Size).FirstOrDefault() ?? 0 });
        if (after != null)
        {
            var a = after;
            sorted = sort switch
            {
                "name" => sorted.Where(x => string.Compare(x.Entry.NormalizedName, a.Name) > 0 || x.Entry.NormalizedName == a.Name && x.Entry.Id.CompareTo(a.Id) > 0),
                "size" => sorted.Where(x => x.Size > a.Size || x.Size == a.Size && x.Entry.Id.CompareTo(a.Id) > 0),
                _ => sorted.Where(x => x.Entry.UpdatedAt < a.UpdatedAt || x.Entry.UpdatedAt == a.UpdatedAt && x.Entry.Id.CompareTo(a.Id) > 0)
            };
        }
        var ordered = sort switch
        {
            "name" => sorted.OrderBy(x => x.Entry.NormalizedName).ThenBy(x => x.Entry.Id),
            "size" => sorted.OrderBy(x => x.Size).ThenBy(x => x.Entry.Id),
            _ => sorted.OrderByDescending(x => x.Entry.UpdatedAt).ThenBy(x => x.Entry.Id)
        };
        var results = await ordered.Take(limit + 1).ToListAsync(ct);
        var more = results.Count > limit; results = results.Take(limit).ToList();
        var dtos = new List<EntryDto>();
        foreach (var row in results) dtos.Add(await DtoAsync(actor, row.Entry, ct));
        var last = results.LastOrDefault();
        return new(dtos, more && last != null ? cursors.Protect(JsonSerializer.Serialize(new ListCursor(scope, last.Entry.Id, last.Entry.NormalizedName, last.Entry.UpdatedAt, last.Size))) : null);
    }

    public async Task<EntryDto> CreateFolderAsync(Guid actor, Guid parentId, string name, CancellationToken ct)
    {
        name = Rules.FileName(name);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await LockForAsync(actor, parentId, true, ct);
        var parent = await RequireAsync(actor, parentId, true, ct);
        if (parent.Kind != EntryKind.Folder) throw new RuleException("not_folder", "The destination must be a folder.", 400);
        await CheckDepthAsync(parentId, null, ct);
        var e = new Entry { DriveId = drive.Id, ParentId = parentId, Kind = EntryKind.Folder, Name = name, NormalizedName = Rules.Normalize(name) };
        db.Entries.Add(e); Change(drive, e, actor, "folder.created");
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return await DtoAsync(actor, e, ct);
    }

    private async Task CheckDepthAsync(Guid parentId, Guid? sourceId, CancellationToken ct)
    {
        Guid? id = parentId; int depth = 0;
        while (id.HasValue)
        {
            if (id == sourceId) throw new RuleException("folder_cycle", "A folder cannot be moved into itself or a descendant.");
            if (++depth >= 128) throw new RuleException("folder_depth", "Maximum folder depth is 128.");
            id = (await db.Entries.AsNoTracking().SingleAsync(e => e.Id == id, ct)).ParentId;
        }
        if (sourceId.HasValue)
        {
            // Validate the deepest descendant too, rather than only the moved folder.
            var height = await db.Database.SqlQuery<int>($"""
                WITH RECURSIVE subtree AS (
                  SELECT "Id", 1 AS depth FROM entries WHERE "Id" = {sourceId.Value}
                  UNION ALL SELECT e."Id", s.depth + 1 FROM entries e JOIN subtree s ON e."ParentId" = s."Id"
                ) SELECT COALESCE(MAX(depth), 1)::int AS "Value" FROM subtree
                """).SingleAsync(ct);
            if (depth + height > 128) throw new RuleException("folder_depth", "This move would exceed the maximum folder depth.");
        }
    }

    public async Task<EntryDto> MutateAsync(Guid actor, Guid id, long? revision, string action, string? name, Guid? parentId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var restore = action == "restore";
        var drive = await LockForAsync(actor, id, true, ct, restore);
        var before = await RequireAsync(actor, id, true, ct, restore);
        if (before.ParentId == null) throw new RuleException("root_protected", "The root folder cannot be changed.");
        if (restore && drive.OwnerId != actor) throw Missing();
        if (restore)
        {
            if (before.DeletedAt == null) throw new RuleException("trash_required", "Restore the explicitly trashed ancestor first.");
            Entry? ancestor = before;
            while (ancestor != null)
            {
                if (ancestor.PurgeJobId != null) throw new RuleException("purging", "Permanent deletion has already started.");
                ancestor = ancestor.ParentId.HasValue ? await db.Entries.AsNoTracking().SingleAsync(x => x.Id == ancestor.ParentId, ct) : null;
            }
        }
        Rules.Revision(before.Revision, revision);
        if (!restore) await RequireAsync(actor, before.ParentId.Value, true, ct);
        var e = await db.Entries.SingleAsync(x => x.Id == id, ct);
        if (action is "move" or "restore")
        {
            var target = await RequireAsync(actor, parentId ?? e.ParentId!.Value, true, ct);
            if (target.DriveId != e.DriveId || target.Kind != EntryKind.Folder) throw new RuleException("invalid_destination", "Choose a folder in the same drive.");
            await CheckDepthAsync(target.Id, e.Id, ct); e.ParentId = target.Id;
        }
        if (name != null) { e.Name = Rules.FileName(name); e.NormalizedName = Rules.Normalize(name); }
        if (action == "trash") e.DeletedAt = DateTimeOffset.UtcNow;
        if (restore) { if (e.PurgeJobId != null) throw new RuleException("purging", "Permanent deletion has already started."); e.DeletedAt = null; }
        e.Revision++; e.UpdatedAt = DateTimeOffset.UtcNow; Change(drive, e, actor, "entry." + action);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return await DtoAsync(actor, e, ct);
    }

    public async Task<ContentDescriptor> ContentAsync(Guid actor, Guid id, Guid? versionId, CancellationToken ct)
    {
        var e = await RequireAsync(actor, id, false, ct);
        if (versionId.HasValue && !await IsOwnerAsync(actor, e.DriveId, ct)) throw Missing();
        return await DescriptorAsync(e, versionId, ct);
    }
    private async Task<ContentDescriptor> DescriptorAsync(Entry e, Guid? versionId, CancellationToken ct)
    {
        var v = await db.Versions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == (versionId ?? e.CurrentVersionId) && x.FileId == e.Id, ct) ?? throw Missing();
        var o = await db.Objects.AsNoTracking().SingleAsync(x => x.Id == v.ObjectId && !x.Deleting, ct);
        return new(e.Id, v.Id, e.Name, o.Key, o.Size, o.Sha256, o.MediaType);
    }

    public async Task<UploadSession> ReserveAsync(Guid actor, UploadRequest request, string key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128) throw new RuleException("idempotency_required", "Supply an Idempotency-Key up to 128 characters.", 400);
        var name = Rules.FileName(request.Name); var partSize = Rules.PartSize(request.SizeBytes);
        if (request.Sha256 != null && (request.Sha256.Length != 64 || !request.Sha256.All(Uri.IsHexDigit))) throw new RuleException("invalid_hash", "SHA-256 must contain 64 hexadecimal characters.", 400);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request))));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var drive = await LockForAsync(actor, request.ParentId, true, ct);
        var old = await db.Uploads.SingleOrDefaultAsync(x => x.ActorId == actor && x.IdempotencyKey == key, ct);
        if (old != null)
        {
            if (old.RequestHash != hash) throw new RuleException("idempotency_conflict", "This key was already used with a different request.");
            await tx.CommitAsync(ct); return old;
        }
        var parent = await RequireAsync(actor, request.ParentId, true, ct);
        if (parent.Kind != EntryKind.Folder) throw new RuleException("not_folder", "Choose a folder.", 400);
        await CheckDepthAsync(parent.Id, null, ct);
        if (request.TargetFileId.HasValue)
        {
            var target = await RequireAsync(actor, request.TargetFileId.Value, true, ct);
            if (target.ParentId != parent.Id || target.Kind != EntryKind.File) throw Missing();
            Rules.Revision(target.Revision, request.BaseRevision);
        }
        Rules.Reserve(drive.UsedBytes, drive.ReservedBytes, drive.QuotaBytes, request.SizeBytes);
        var s = new UploadSession { DriveId = drive.Id, ActorId = actor, ParentId = parent.Id, FileId = request.TargetFileId,
            BaseRevision = request.BaseRevision, Name = name, Size = request.SizeBytes, PartSize = partSize,
            ExpectedHash = request.Sha256?.ToLowerInvariant(), IdempotencyKey = key, RequestHash = hash };
        s.ObjectKey = $"objects/{drive.Id}/{s.Id}";
        drive.ReservedBytes += s.Size; db.Uploads.Add(s);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return s;
    }
    public async Task<UploadSession> GetAsync(Guid actor, Guid id, CancellationToken ct)
    {
        var s = await db.Uploads.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw Missing();
        if (s.ActorId != actor && !await IsOwnerAsync(actor, s.DriveId, ct)) throw Missing();
        if (s.State is UploadState.Initiating or UploadState.Uploading) await RequireAsync(actor, s.ParentId, true, ct);
        return s;
    }
    public async Task SetProviderIdAsync(Guid id, string providerId, CancellationToken ct)
    {
        // A conditional write elects one initializer. Losing provider uploads must be aborted by caller.
        var count = await db.Uploads.Where(x => x.Id == id && x.State == UploadState.Initiating)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ProviderUploadId, providerId).SetProperty(x => x.State, UploadState.Uploading), ct);
        if (count != 1) throw new RuleException("upload_initialization_race", "Upload initialization is already complete; retry using the session.");
        var tracked = db.ChangeTracker.Entries<UploadSession>().SingleOrDefault(e => e.Entity.Id == id);
        if (tracked != null) await tracked.ReloadAsync(ct);
    }
    public async Task SealAsync(Guid actor, Guid id, CancellationToken ct)
    {
        var s = await GetAsync(actor, id, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockDriveAsync(s.DriveId, ct);
        s = await db.Uploads.SingleAsync(x => x.Id == id, ct);
        await RequireAsync(actor, s.ParentId, true, ct);
        if (s.State == UploadState.Ready || s.State is UploadState.Completing or UploadState.Verifying) return;
        if (s.State != UploadState.Uploading || s.ExpiresAt <= DateTimeOffset.UtcNow) throw new RuleException("upload_not_active", "This session cannot be completed.");
        s.State = UploadState.Completing;
        db.Jobs.Add(new() { Kind = "verify", SubjectId = s.Id });
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
    public async Task CancelAsync(Guid actor, Guid id, CancellationToken ct)
    {
        var s = await GetAsync(actor, id, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockDriveAsync(s.DriveId, ct);
        s = await db.Uploads.SingleAsync(x => x.Id == id, ct);
        if (s.State == UploadState.Ready) throw new RuleException("already_published", "This file is published; move it to Trash instead.");
        if (s.State != UploadState.Aborted) s.State = UploadState.AbortPending;
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
}
