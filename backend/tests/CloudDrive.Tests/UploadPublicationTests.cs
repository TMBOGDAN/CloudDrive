using CloudDrive.Application;
using CloudDrive.Domain.Models.Files;
using CloudDrive.Domain.Models.Storage;
using CloudDrive.Infrastructure.ObjectStorage;
using CloudDrive.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CloudDrive.Tests;

[Trait("Category", "Integration")]
public sealed class UploadPublicationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task SnapshotKeepsItsBaselineWhileLaterChangesRemainInFeed()
    {
        var ct = TestContext.Current.CancellationToken; await using var db = new AppDbContext(fixture.Options);
        var user = new AppUser { Id = Guid.NewGuid(), UserName = Guid.NewGuid().ToString() };
        var drive = new Drive { OwnerId = user.Id }; var root = new Entry { DriveId = drive.Id, Name = "Root", NormalizedName = "ROOT" };
        db.Users.Add(user); db.Drives.Add(drive); db.Entries.Add(root); await db.SaveChangesAsync(ct);
        var store = new WorkspaceStore(db); var folder = await store.CreateFolderAsync(user.Id, root.Id, "Before", ct);
        var snapshot = new DriveSnapshot { DriveId = drive.Id, OwnerId = user.Id };
        var job = new BackgroundJob { Kind = "snapshot", SubjectId = snapshot.Id }; snapshot.JobId = job.Id;
        db.Set<DriveSnapshot>().Add(snapshot); db.Jobs.Add(job); await db.SaveChangesAsync(ct);
        var processor = new JobProcessor(db, store, new FakeObjects(), Options.Create(new StorageOptions { AllowUnscannedDevelopment = true }), new DevelopmentEnvironment(), NullLogger<JobProcessor>.Instance);
        for (var i = 0; i < 10 && await processor.RunOneAsync(ct); i++) { }
        await store.MutateAsync(user.Id, folder.Id, folder.Revision, "rename", "After", null, ct);
        db.ChangeTracker.Clear();
        var saved = await db.Set<DriveSnapshot>().SingleAsync(x => x.Id == snapshot.Id, ct); Assert.True(saved.Ready);
        Assert.Equal("Before", (await db.Set<SnapshotEntry>().SingleAsync(x => x.SnapshotId == snapshot.Id && x.EntryId == folder.Id, ct)).Name);
        Assert.Contains(await db.Changes.Where(x => x.DriveId == drive.Id && x.Sequence > saved.BaseSequence).ToListAsync(ct), x => x.Operation == "entry.rename");
    }
    [Fact]
    public async Task PublicationIsVerifiedIdempotentAndDeduplicatedWithinDrive()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new AppDbContext(fixture.Options);
        var user = new AppUser { Id = Guid.NewGuid(), UserName = Guid.NewGuid().ToString(), EmailConfirmed = true };
        var drive = new Drive { OwnerId = user.Id, QuotaBytes = 100 };
        var root = new Entry { DriveId = drive.Id, Name = "Root", NormalizedName = "ROOT" };
        db.Users.Add(user); db.Drives.Add(drive); db.Entries.Add(root); await db.SaveChangesAsync(ct);
        var store = new WorkspaceStore(db); var objects = new FakeObjects();
        var first = await store.ReserveAsync(user.Id, new(root.Id, "first.bin", 4, null, null, null), "first", ct);
        await store.SetProviderIdAsync(first.Id, "provider-1", ct); objects.Values[first.ObjectKey] = [1, 2, 3, 4]; await store.SealAsync(user.Id, first.Id, ct);
        var processor = new JobProcessor(db, store, objects, Options.Create(new StorageOptions { AllowUnscannedDevelopment = true }), new DevelopmentEnvironment(), NullLogger<JobProcessor>.Instance);
        await processor.RunOneAsync(ct);
        db.ChangeTracker.Clear();
        Assert.Equal(UploadState.Ready, (await db.Uploads.SingleAsync(x => x.Id == first.Id, ct)).State);
        Assert.Equal(4, (await db.Drives.SingleAsync(x => x.Id == drive.Id, ct)).UsedBytes);
        Assert.Equal(0, (await db.Drives.SingleAsync(x => x.Id == drive.Id, ct)).ReservedBytes);
        var second = await store.ReserveAsync(user.Id, new(root.Id, "second.bin", 4, null, null, null), "second", ct);
        await store.SetProviderIdAsync(second.Id, "provider-2", ct); objects.Values[second.ObjectKey] = [1, 2, 3, 4]; await store.SealAsync(user.Id, second.Id, ct);
        await processor.RunOneAsync(ct); db.ChangeTracker.Clear();
        Assert.Single(await db.Objects.Where(x => x.DriveId == drive.Id).ToListAsync(ct));
        Assert.Equal(8, (await db.Drives.SingleAsync(x => x.Id == drive.Id, ct)).UsedBytes);
        Assert.Equal(2, await db.Versions.CountAsync(v => db.Entries.Any(e => e.Id == v.FileId && e.DriveId == drive.Id), ct));
        await store.SealAsync(user.Id, first.Id, ct);
        Assert.Equal(2, await db.Versions.CountAsync(v => db.Entries.Any(e => e.Id == v.FileId && e.DriveId == drive.Id), ct));
    }
    [Fact]
    public async Task IncorrectHashNeverPublishesAndCleanupReleasesReservationOnce()
    {
        var ct = TestContext.Current.CancellationToken; await using var db = new AppDbContext(fixture.Options);
        var user = new AppUser { Id = Guid.NewGuid(), UserName = Guid.NewGuid().ToString() };
        var drive = new Drive { OwnerId = user.Id, QuotaBytes = 100 }; var root = new Entry { DriveId = drive.Id, Name = "Root", NormalizedName = "ROOT" };
        db.Users.Add(user); db.Drives.Add(drive); db.Entries.Add(root); await db.SaveChangesAsync(ct);
        var store = new WorkspaceStore(db); var objects = new FakeObjects();
        var s = await store.ReserveAsync(user.Id, new(root.Id, "bad.bin", 4, new string('0', 64), null, null), "bad", ct);
        await store.SetProviderIdAsync(s.Id, "provider", ct); objects.Values[s.ObjectKey] = [1, 2, 3, 4]; await store.SealAsync(user.Id, s.Id, ct);
        var processor = new JobProcessor(db, store, objects, Options.Create(new StorageOptions { AllowUnscannedDevelopment = true }), new DevelopmentEnvironment(), NullLogger<JobProcessor>.Instance);
        // Other tests may leave a harmless delete job queued; process until this durable verification is terminal.
        for (var i = 0; i < 10 && await processor.RunOneAsync(ct); i++) { }
        await processor.SweepAsync(ct); await processor.SweepAsync(ct); db.ChangeTracker.Clear();
        Assert.False(await db.Entries.AnyAsync(e => e.DriveId == drive.Id && e.Kind == EntryKind.File, ct));
        var actual = await db.Drives.SingleAsync(x => x.Id == drive.Id, ct); Assert.Equal(0, actual.UsedBytes); Assert.Equal(0, actual.ReservedBytes);
    }
    private sealed class DevelopmentEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
    private sealed class FakeObjects : IObjectStore
    {
        public Dictionary<string, byte[]> Values { get; } = [];
        public Task<long?> LengthAsync(string key, CancellationToken ct) => Task.FromResult(Values.TryGetValue(key, out var value) ? (long?)value.Length : null);
        public Task<Stream> ReadAsync(string key, long? start, long? end, CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream(Values[key]));
        public Task DeleteAsync(string key, CancellationToken ct) { Values.Remove(key); return Task.CompletedTask; }
        public Task AbortAsync(string key, string uploadId, CancellationToken ct) => Task.CompletedTask;
        public Task PutEmptyAsync(string key, CancellationToken ct) { Values[key] = []; return Task.CompletedTask; }
        public Task<string> InitiateAsync(string key, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> SignPartAsync(string key, string uploadId, int number, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<PartReceipt>> PartsAsync(string key, string uploadId, CancellationToken ct) => throw new NotSupportedException();
        public Task<PartReceipt> PutPartAsync(string key, string uploadId, int number, Stream body, long length, CancellationToken ct) => throw new NotSupportedException();
        public Task CompleteAsync(string key, string uploadId, IReadOnlyList<PartReceipt> parts, CancellationToken ct) => throw new NotSupportedException();
    }
}
