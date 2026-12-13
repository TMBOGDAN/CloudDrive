using Microsoft.AspNetCore.DataProtection;
using System.Security.Claims;
using System.Text.Json;
using CloudDrive.Api.Identity;
using CloudDrive.Api.Validation;
using CloudDrive.Application;
using CloudDrive.Domain.Common;
using CloudDrive.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CloudDrive.Api;

public static class WorkspaceEndpoints
{
    public static long? Revision(HttpRequest request)
    {
        var value = request.Headers.IfMatch.ToString().Trim('"');
        return long.TryParse(value, out var rev) ? rev : null;
    }
    private static EntryDto ETag(HttpContext http, EntryDto dto) { http.Response.Headers.ETag = $"\"{dto.Revision}\""; return dto; }
    public static void MapWorkspace(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization().RequireRateLimiting("api");
        api.MapGet("/drives/me", async (ClaimsPrincipal actor, WorkspaceStore store, AppDbContext db, CancellationToken ct) =>
        {
            var drive = await store.OwnDriveAsync(actor.UserId(), ct);
            var root = await db.Entries.AsNoTracking().SingleAsync(e => e.DriveId == drive.Id && e.ParentId == null, ct);
            return new { drive.Id, RootId = root.Id, drive.QuotaBytes, drive.UsedBytes, drive.ReservedBytes, drive.Revision };
        });
        api.MapGet("/users/me/storage", async (ClaimsPrincipal actor, WorkspaceStore store, CancellationToken ct) =>
        { var d = await store.OwnDriveAsync(actor.UserId(), ct); return new StorageUsage(d.QuotaBytes, d.UsedBytes, d.ReservedBytes); });
        api.MapGet("/entries", (ClaimsPrincipal a, WorkspaceStore s, string? q, int? limit, string? cursor, string? sort, string? kind, CancellationToken ct) => s.ListAsync(a.UserId(), null, q, false, limit ?? 50, cursor, ct, sort ?? "name", kind));
        api.MapGet("/entries/shared-with-me", (ClaimsPrincipal a, WorkspaceStore s, CancellationToken ct) => s.SharedWithMeAsync(a.UserId(), ct));
        api.MapGet("/entries/{id:guid}/ancestors", (Guid id, ClaimsPrincipal a, WorkspaceStore s, CancellationToken ct) => s.AncestorsAsync(a.UserId(), id, ct));
        api.MapGet("/entries/{id:guid}/metadata", async (Guid id, ClaimsPrincipal a, WorkspaceStore s, AppDbContext db, CancellationToken ct) =>
        { await s.RequireAsync(a.UserId(), id, false, ct); return await db.Set<Domain.Models.Files.EntryMetadata>().AsNoTracking().Where(x => x.EntryId == id).ToDictionaryAsync(x => x.Key, x => x.Value, ct); });
        api.MapPut("/entries/{id:guid}/metadata", async (Guid id, Dictionary<string, string> values, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) =>
        { await s.SetMetadataAsync(a.UserId(), id, Revision(h.Request), values, ct); return Results.NoContent(); })
            .WithRequestValidation<Dictionary<string, string>>();
        api.MapPost("/drives/{id:guid}/snapshots", async (Guid id, ClaimsPrincipal a, WorkspaceStore s, AppDbContext db, CancellationToken ct) =>
        {
            var drive = await s.OwnDriveAsync(a.UserId(), ct); if (drive.Id != id) throw WorkspaceStore.Missing();
            if (await db.Set<Domain.Models.Files.DriveSnapshot>().CountAsync(x => x.DriveId == id && x.ExpiresAt > DateTimeOffset.UtcNow, ct) >= 3)
                throw new RuleException("snapshot_limit", "Wait for an existing snapshot to expire before creating another.");
            var snapshot = new Domain.Models.Files.DriveSnapshot { DriveId = id, OwnerId = a.UserId() };
            var job = new Domain.Models.Storage.BackgroundJob { Kind = "snapshot", SubjectId = snapshot.Id }; snapshot.JobId = job.Id;
            db.Set<Domain.Models.Files.DriveSnapshot>().Add(snapshot); db.Jobs.Add(job); await db.SaveChangesAsync(ct);
            return Results.Accepted($"/api/v1/snapshots/{snapshot.Id}", new { snapshot.Id, snapshot.JobId });
        });
        api.MapGet("/snapshots/{id:guid}", async (Guid id, ClaimsPrincipal a, AppDbContext db, CancellationToken ct) =>
            await db.Set<Domain.Models.Files.DriveSnapshot>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.OwnerId == a.UserId(), ct) ?? throw WorkspaceStore.Missing());
        api.MapGet("/snapshots/{id:guid}/entries", async (Guid id, Guid? after, ClaimsPrincipal a, AppDbContext db, CancellationToken ct) =>
        {
            var snapshot = await db.Set<Domain.Models.Files.DriveSnapshot>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.OwnerId == a.UserId(), ct) ?? throw WorkspaceStore.Missing();
            if (snapshot.ExpiresAt <= DateTimeOffset.UtcNow) throw new RuleException("snapshot_expired", "Create a fresh snapshot.", 410);
            if (!snapshot.Ready) return Results.Accepted($"/api/v1/snapshots/{id}");
            var rows = await db.Set<Domain.Models.Files.SnapshotEntry>().AsNoTracking().Where(x => x.SnapshotId == id && (!after.HasValue || x.EntryId.CompareTo(after.Value) > 0)).OrderBy(x => x.EntryId).Take(201).ToListAsync(ct);
            return Results.Ok(new { snapshot.BaseSequence, items = rows.Take(200), nextCursor = rows.Count > 200 ? rows[199].EntryId.ToString() : null });
        });
        api.MapPost("/entries/{id:guid}/recipient-resolution", async (Guid id, EmailRequest r, ClaimsPrincipal a, WorkspaceStore s, AppDbContext db, CancellationToken ct) =>
        {
            var entry = await s.GetEntryAsync(a.UserId(), id, ct); if (!entry.IsOwner) throw WorkspaceStore.Missing();
            var email = r.Email.Trim().ToUpperInvariant();
            var recipient = await db.Users.AsNoTracking().Where(u => u.NormalizedEmail == email && !u.Disabled && u.EmailConfirmed).Select(u => new { u.Id, u.DisplayName }).SingleOrDefaultAsync(ct);
            return recipient is null ? Results.NotFound() : Results.Ok(recipient);
        })
            .WithRequestValidation<EmailRequest>();
        api.MapGet("/folders/{id:guid}/children", (Guid id, ClaimsPrincipal a, WorkspaceStore s, int? limit, string? cursor, string? sort, string? kind, CancellationToken ct) => s.ListAsync(a.UserId(), id, null, false, limit ?? 50, cursor, ct, sort ?? "name", kind));
        api.MapGet("/entries/{id:guid}", async (Guid id, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) => ETag(h, await s.GetEntryAsync(a.UserId(), id, ct)));
        api.MapPost("/folders", async (FolderRequest r, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) =>
        { var e = ETag(h, await s.CreateFolderAsync(a.UserId(), r.ParentId, r.Name, ct)); return Results.Created($"/api/v1/entries/{e.Id}", e); })
            .WithRequestValidation<FolderRequest>();
        api.MapPatch("/entries/{id:guid}", async (Guid id, RenameRequest r, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) => ETag(h, await s.MutateAsync(a.UserId(), id, Revision(h.Request), "rename", r.Name, null, ct)))
            .WithRequestValidation<RenameRequest>();
        api.MapPost("/entries/{id:guid}/move", async (Guid id, MoveRequest r, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) => ETag(h, await s.MutateAsync(a.UserId(), id, Revision(h.Request), "move", null, r.DestinationParentId, ct)))
            .WithRequestValidation<MoveRequest>();
        api.MapPost("/files/{id:guid}/copies", async (Guid id, CopyRequest r, ClaimsPrincipal a, WorkspaceStore s, CancellationToken ct) =>
        { var e = await s.CopyAsync(a.UserId(), id, r.DestinationParentId, r.Name, ct); return Results.Created($"/api/v1/entries/{e.Id}", e); })
            .WithRequestValidation<CopyRequest>();
        api.MapDelete("/entries/{id:guid}", async (Guid id, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) =>
        { await s.MutateAsync(a.UserId(), id, Revision(h.Request), "trash", null, null, ct); return Results.NoContent(); });
        api.MapGet("/trash", (ClaimsPrincipal a, WorkspaceStore s, int? limit, string? cursor, CancellationToken ct) => s.ListAsync(a.UserId(), null, null, true, limit ?? 50, cursor, ct));
        api.MapPost("/trash/{id:guid}/restore", async (Guid id, RestoreRequest r, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) => ETag(h, await s.MutateAsync(a.UserId(), id, Revision(h.Request), "restore", r.Name, r.DestinationParentId, ct)))
            .WithRequestValidation<RestoreRequest>();
        api.MapDelete("/trash/{id:guid}", async (Guid id, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) => Results.Accepted(value: new { id = await s.PurgeAsync(a.UserId(), id, Revision(h.Request), ct) }));
        api.MapPost("/uploads", async (UploadRequest r, ClaimsPrincipal a, UploadCoordinator uploads, HttpContext h, CancellationToken ct) =>
        { var s = await uploads.InitiateAsync(a.UserId(), r, h.Request.Headers["Idempotency-Key"].ToString(), ct); return Results.Created($"/api/v1/uploads/{s.Id}", s); })
            .WithRequestValidation<UploadRequest>();
        api.MapGet("/uploads/{id:guid}", (Guid id, ClaimsPrincipal a, UploadCoordinator s, CancellationToken ct) => s.GetAsync(a.UserId(), id, ct));
        api.MapPost("/uploads/{id:guid}/part-urls", (Guid id, PartsRequest r, ClaimsPrincipal a, UploadCoordinator s, CancellationToken ct) => s.SignAsync(a.UserId(), id, r.PartNumbers, ct))
            .WithRequestValidation<PartsRequest>();
        api.MapPut("/uploads/{id:guid}/parts/{number:int}", async (Guid id, int number, ClaimsPrincipal a, IUploadRepository repo, IObjectStore storage, HttpContext h, CancellationToken ct) =>
        {
            var s = await repo.GetAsync(a.UserId(), id, ct);
            var expected = Math.Min(s.PartSize, s.Size - (number - 1L) * s.PartSize);
            if (s.State != Domain.Models.Storage.UploadState.Uploading || s.ExpiresAt <= DateTimeOffset.UtcNow || number < 1 || expected <= 0 || h.Request.ContentLength != expected)
                throw new RuleException("invalid_part", "Part number, length or session state is invalid.", 400);
            return await storage.PutPartAsync(s.ObjectKey, s.ProviderUploadId!, number, h.Request.Body, expected, ct);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(128L * 1024 * 1024));
        api.MapPost("/uploads/{id:guid}/complete", async (Guid id, ClaimsPrincipal a, IUploadRepository s, CancellationToken ct) => { await s.SealAsync(a.UserId(), id, ct); return Results.Accepted($"/api/v1/uploads/{id}"); });
        api.MapDelete("/uploads/{id:guid}", async (Guid id, ClaimsPrincipal a, IUploadRepository s, CancellationToken ct) => { await s.CancelAsync(a.UserId(), id, ct); return Results.Accepted($"/api/v1/uploads/{id}"); });
        api.MapMethods("/files/{id:guid}/content", ["GET", "HEAD"], async (Guid id, ClaimsPrincipal a, WorkspaceStore s, IObjectStore storage, AppDbContext db, HttpContext h, CancellationToken ct) =>
        {
            var content = await s.ContentAsync(a.UserId(), id, null, ct);
            var entry = await s.RequireAsync(a.UserId(), id, false, ct);
            db.Audits.Add(new() { ActorId = a.UserId(), DriveId = entry.DriveId, EntryId = id, Action = "download.started" }); await db.SaveChangesAsync(ct);
            await ServeAsync(content, storage, h, ct);
        });
        api.MapGet("/files/{id:guid}/versions", (Guid id, ClaimsPrincipal a, WorkspaceStore s, CancellationToken ct) => s.VersionsAsync(a.UserId(), id, ct));
        api.MapGet("/files/{id:guid}/versions/{version:guid}/content", async (Guid id, Guid version, ClaimsPrincipal a, WorkspaceStore s, IObjectStore storage, HttpContext h, CancellationToken ct) => await ServeAsync(await s.ContentAsync(a.UserId(), id, version, ct), storage, h, ct));
        api.MapPost("/files/{id:guid}/versions/{version:guid}/restore", async (Guid id, Guid version, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) => { await s.RestoreVersionAsync(a.UserId(), id, version, Revision(h.Request), ct); return Results.Created($"/api/v1/files/{id}/versions", (object?)null); });
        api.MapDelete("/files/{id:guid}/versions/{version:guid}", async (Guid id, Guid version, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) => { await s.DeleteVersionAsync(a.UserId(), id, version, Revision(h.Request), ct); return Results.NoContent(); });
        api.MapGet("/entries/{id:guid}/grants", (Guid id, ClaimsPrincipal a, WorkspaceStore s, CancellationToken ct) => s.GrantsAsync(a.UserId(), id, ct));
        api.MapPut("/entries/{id:guid}/grants/{user:guid}", async (Guid id, Guid user, GrantRequest r, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) => { await s.SetGrantAsync(a.UserId(), id, user, r.Editor, r.Inherit, r.ExpiresAt, Revision(h.Request), ct); return Results.NoContent(); })
            .WithRequestValidation<GrantRequest>();
        api.MapDelete("/entries/{id:guid}/grants/{user:guid}", async (Guid id, Guid user, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, CancellationToken ct) => { await s.RevokeGrantAsync(a.UserId(), id, user, Revision(h.Request), ct); return Results.NoContent(); });
        api.MapPost("/entries/{id:guid}/share-links", (Guid id, ShareRequest r, ClaimsPrincipal a, WorkspaceStore s, CancellationToken ct) => s.CreateShareAsync(a.UserId(), id, r, ct))
            .WithRequestValidation<ShareRequest>();
        api.MapGet("/entries/{id:guid}/share-links", (Guid id, ClaimsPrincipal a, WorkspaceStore s, CancellationToken ct) => s.SharesAsync(a.UserId(), id, ct));
        api.MapDelete("/share-links/{id:guid}", async (Guid id, ClaimsPrincipal a, WorkspaceStore s, CancellationToken ct) => { await s.RevokeShareAsync(a.UserId(), id, ct); return Results.NoContent(); });
        api.MapGet("/notifications", async (ClaimsPrincipal a, AppDbContext db, CancellationToken ct) => await db.Notifications.AsNoTracking().Where(x => x.UserId == a.UserId()).OrderByDescending(x => x.CreatedAt).Take(100).Select(x => new { x.Id, x.Message, x.EntryId, x.CreatedAt, x.ReadAt }).ToListAsync(ct));
        api.MapPatch("/notifications/{id:guid}", async (Guid id, ClaimsPrincipal a, AppDbContext db, CancellationToken ct) => { await db.Notifications.Where(x => x.Id == id && x.UserId == a.UserId()).ExecuteUpdateAsync(s => s.SetProperty(x => x.ReadAt, DateTimeOffset.UtcNow), ct); return Results.NoContent(); });
        api.MapGet("/activity/me", async (ClaimsPrincipal a, AppDbContext db, WorkspaceStore s, CancellationToken ct) => { var d = await s.OwnDriveAsync(a.UserId(), ct); return await db.Audits.AsNoTracking().Where(x => x.DriveId == d.Id).OrderByDescending(x => x.OccurredAt).Take(100).ToListAsync(ct); });
        api.MapGet("/drives/{id:guid}/changes", async (Guid id, long? after, ClaimsPrincipal a, AppDbContext db, WorkspaceStore s, CancellationToken ct) =>
        { var d = await s.OwnDriveAsync(a.UserId(), ct); if (d.Id != id) throw WorkspaceStore.Missing(); return await db.Changes.AsNoTracking().Where(x => x.DriveId == id && x.Sequence > (after ?? 0)).OrderBy(x => x.Sequence).Take(200).ToListAsync(ct); });
        app.MapSharedRoutes();
        api.MapGet("/jobs/{id:guid}", async (Guid id, ClaimsPrincipal a, AppDbContext db, CancellationToken ct) =>
        {
            var job = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw WorkspaceStore.Missing();
            var own = await db.Uploads.AnyAsync(x => x.Id == job.SubjectId && x.ActorId == a.UserId(), ct)
                || await db.Set<Domain.Models.Files.DriveSnapshot>().AnyAsync(x => x.Id == job.SubjectId && x.OwnerId == a.UserId(), ct)
                || await db.Entries.AnyAsync(e => e.Id == job.SubjectId && db.Drives.Any(d => d.Id == e.DriveId && d.OwnerId == a.UserId()), ct);
            if (!own) throw WorkspaceStore.Missing();
            return new { job.Id, job.Kind, state = job.Done ? job.Error == null ? "Succeeded" : "Failed" : job.LeaseUntil > DateTimeOffset.UtcNow ? "Running" : "Queued", failureCode = job.Error };
        });
        app.MapGet("/api/v1/admin/audit-events", async (AppDbContext db, CancellationToken ct) =>
            await db.Audits.AsNoTracking().OrderByDescending(x => x.OccurredAt).Take(200).ToListAsync(ct))
            .RequireAuthorization(policy => policy.RequireRole("Auditor")).RequireRateLimiting("api");
        app.MapPut("/api/v1/admin/drives/{id:guid}/quota", async (Guid id, QuotaRequest r, HttpContext h, AppDbContext db, ClaimsPrincipal a, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var d = await db.Drives.FromSqlInterpolated($"SELECT * FROM drives WHERE \"Id\" = {id} FOR UPDATE").SingleOrDefaultAsync(ct) ?? throw WorkspaceStore.Missing();
            Rules.Revision(d.Revision, Revision(h.Request)); Rules.Reserve(d.UsedBytes, d.ReservedBytes, r.QuotaBytes, 0);
            d.QuotaBytes = r.QuotaBytes; d.Revision++; db.Audits.Add(new() { ActorId = a.UserId(), DriveId = id, Action = "quota.updated" });
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return new { d.Id, d.QuotaBytes, d.UsedBytes, d.ReservedBytes, d.Revision };
        }).RequireAuthorization(policy => policy.RequireRole("Administrator")).RequireRateLimiting("api")
            .WithRequestValidation<QuotaRequest>();
    }

    public static async Task ServeAsync(ContentDescriptor content, IObjectStore storage, HttpContext http, CancellationToken ct)
    {
        var etag = $"\"{content.VersionId}-{content.Hash}\"";
        http.Response.Headers.ETag = etag; http.Response.Headers.AcceptRanges = "bytes";
        http.Response.Headers.ContentDisposition = $"attachment; filename*=UTF-8''{Uri.EscapeDataString(content.Name)}";
        http.Response.ContentType = content.MediaType;
        if (http.Request.Headers.IfNoneMatch.ToString() == etag) { http.Response.StatusCode = 304; return; }
        long start = 0, end = content.Size - 1;
        var range = http.Request.Headers.Range.ToString(); var partial = false;
        if (range.Length > 0 && (http.Request.Headers.IfRange.Count == 0 || http.Request.Headers.IfRange.ToString() == etag))
        {
            var parsed = System.Net.Http.Headers.RangeHeaderValue.TryParse(range, out var r);
            if (!parsed || r!.Unit != "bytes" || r.Ranges.Count != 1 || content.Size == 0) { InvalidRange(); return; }
            var value = r.Ranges.Single();
            if (value.From.HasValue) { start = value.From.Value; end = Math.Min(value.To ?? end, end); }
            else { start = Math.Max(0, content.Size - (value.To ?? 0)); }
            if (start >= content.Size || start > end) { InvalidRange(); return; }
            partial = true; http.Response.StatusCode = 206; http.Response.Headers.ContentRange = $"bytes {start}-{end}/{content.Size}";
        }
        http.Response.ContentLength = content.Size == 0 ? 0 : end - start + 1;
        if (HttpMethods.IsHead(http.Request.Method) || content.Size == 0) return;
        await using var stream = await storage.ReadAsync(content.Key, partial ? start : null, partial ? end : null, ct);
        await stream.CopyToAsync(http.Response.Body, 256 * 1024, ct);
        void InvalidRange() { http.Response.StatusCode = 416; http.Response.Headers.ContentRange = $"bytes */{content.Size}"; }
    }

    private static void MapSharedRoutes(this WebApplication app)
    {
        var shared = app.MapGroup("/api/v1").RequireRateLimiting("auth");
        shared.MapPost("/share-links/resolve", async (ResolveRequest r, ClaimsPrincipal a, WorkspaceStore s, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider protection, CancellationToken ct) =>
        {
            Guid? actor = a.Identity?.IsAuthenticated == true ? a.UserId() : null;
            var access = await s.ResolveShareAsync(r.Token, actor, ct);
            var payload = JsonSerializer.Serialize(new ShareCapability(access.ShareId, access.RootId, actor, DateTimeOffset.UtcNow.AddMinutes(5)));
            var token = protection.CreateProtector("CloudDrive.Share.v1").Protect(payload);
            return new { access.ShareId, access.RootId, access.Name, access.Folder, shareAccessToken = token };
        })
            .WithRequestValidation<ResolveRequest>();
        shared.MapGet("/shared/{shareId:guid}/files/{id:guid}/content", async (Guid shareId, Guid id, ClaimsPrincipal a, WorkspaceStore s, IObjectStore objects, HttpContext h, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider p, CancellationToken ct) =>
        {
            var capability = Capability(shareId, a, h, p);
            await ServeAsync(await s.SharedContentAsync(shareId, capability.Root, id, capability.Actor, ct), objects, h, ct);
        });
        shared.MapGet("/shared/{shareId:guid}/folders/{id:guid}/children", (Guid shareId, Guid id, ClaimsPrincipal a, WorkspaceStore s, HttpContext h, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider p, CancellationToken ct) =>
        { var capability = Capability(shareId, a, h, p); return s.SharedChildrenAsync(shareId, capability.Root, id, capability.Actor, ct); });
    }
    private static ShareCapability Capability(Guid share, ClaimsPrincipal a, HttpContext h, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider p)
    {
        try
        {
            var payload = p.CreateProtector("CloudDrive.Share.v1").Unprotect(h.Request.Headers["X-Share-Access"].ToString());
            var c = JsonSerializer.Deserialize<ShareCapability>(payload)!;
            if (c.Share != share || c.Expires <= DateTimeOffset.UtcNow || c.Actor.HasValue && (a.Identity?.IsAuthenticated != true || a.UserId() != c.Actor)) throw WorkspaceStore.Missing();
            return c;
        }
        catch (System.Security.Cryptography.CryptographicException) { throw WorkspaceStore.Missing(); }
    }
}

