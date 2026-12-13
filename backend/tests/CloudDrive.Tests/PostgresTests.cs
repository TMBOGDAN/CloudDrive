using CloudDrive.Application;
using CloudDrive.Domain.Common;
using CloudDrive.Domain.Models.Files;
using CloudDrive.Domain.Models.Storage;
using CloudDrive.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

namespace CloudDrive.Tests;

public sealed class PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? container;
    private readonly string? external = Environment.GetEnvironmentVariable("CLOUDDRIVE_TEST_DATABASE");
    private string? isolatedConnection;
    private string? isolatedDatabase;
    public DbContextOptions<AppDbContext> Options => new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(isolatedConnection ?? container!.GetConnectionString()).Options;
    public async ValueTask InitializeAsync()
    {
        if (external == null) { container = new PostgreSqlBuilder("postgres:17").Build(); await container.StartAsync(); }
        else
        {
            var builder = new Npgsql.NpgsqlConnectionStringBuilder(external);
            if (!builder.Database!.StartsWith("clouddrive_test", StringComparison.Ordinal))
                throw new InvalidOperationException("External integration database names must start with clouddrive_test.");
            isolatedDatabase = "clouddrive_test_" + Guid.NewGuid().ToString("N");
            await using var admin = new Npgsql.NpgsqlConnection(external); await admin.OpenAsync();
            // Identifier is generated exclusively from a fixed prefix and a GUID, never request input.
            await using var command = new Npgsql.NpgsqlCommand($"CREATE DATABASE \"{isolatedDatabase}\"", admin); await command.ExecuteNonQueryAsync();
            builder.Database = isolatedDatabase; isolatedConnection = builder.ConnectionString;
        }
        await using var db = new AppDbContext(Options); await db.Database.MigrateAsync();
    }
    public async ValueTask DisposeAsync()
    {
        if (container != null) await container.DisposeAsync();
        if (isolatedDatabase != null)
        {
            await using var admin = new Npgsql.NpgsqlConnection(external); await admin.OpenAsync();
            await using var command = new Npgsql.NpgsqlCommand($"DROP DATABASE \"{isolatedDatabase}\" WITH (FORCE)", admin); await command.ExecuteNonQueryAsync();
        }
    }
}

[Trait("Category", "Integration")]
public sealed class PostgresTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task KeysetCursorRespectsDatabaseSortAndRejectsChangedFilters()
    {
        var ct = TestContext.Current.CancellationToken; var s = await SeedAsync(); await using var db = new AppDbContext(fixture.Options);
        var store = new WorkspaceStore(db);
        foreach (var name in new[] { "Zulu", "Alpha", "Bravo" }) await store.CreateFolderAsync(s.User, s.Root, name, ct);
        var first = await store.ListAsync(s.User, s.Root, null, false, 2, null, ct);
        Assert.Equal(new[] { "Alpha", "Bravo" }, first.Items.Select(x => x.Name)); Assert.NotNull(first.NextCursor);
        var second = await store.ListAsync(s.User, s.Root, null, false, 2, first.NextCursor, ct);
        Assert.Equal("Zulu", Assert.Single(second.Items).Name);
        Assert.Equal("invalid_cursor", (await Assert.ThrowsAsync<RuleException>(() => store.ListAsync(s.User, s.Root, null, false, 2, first.NextCursor, ct, "size"))).Code);
    }
    [Fact]
    public async Task MetadataUpdateRequiresRevisionAndDoesNotMutateIdentity()
    {
        var ct = TestContext.Current.CancellationToken; var s = await SeedAsync(); await using var db = new AppDbContext(fixture.Options);
        var store = new WorkspaceStore(db); var folder = await store.CreateFolderAsync(s.User, s.Root, "Metadata", ct);
        await store.SetMetadataAsync(s.User, folder.Id, folder.Revision, new() { ["project"] = "CloudDrive" }, ct);
        var changed = await store.GetEntryAsync(s.User, folder.Id, ct); Assert.Equal(folder.Revision + 1, changed.Revision); Assert.Equal(folder.Id, changed.Id);
        Assert.Equal("CloudDrive", (await db.Set<EntryMetadata>().SingleAsync(x => x.EntryId == folder.Id, ct)).Value);
    }
    private async Task<(Guid User, Guid Root, Guid Drive)> SeedAsync(long quota = 20)
    {
        await using var db = new AppDbContext(fixture.Options);
        var user = new AppUser { Id = Guid.NewGuid(), UserName = Guid.NewGuid().ToString(), EmailConfirmed = true };
        var drive = new Drive { OwnerId = user.Id, QuotaBytes = quota };
        var root = new Entry { DriveId = drive.Id, Name = "Root", NormalizedName = "ROOT" };
        db.Users.Add(user); db.Drives.Add(drive); db.Entries.Add(root); await db.SaveChangesAsync(); return (user.Id, root.Id, drive.Id);
    }
    [Fact]
    public async Task ConcurrentReservationsCannotSpendTheSameFreeBytes()
    {
        var s = await SeedAsync(10);
        async Task<bool> Reserve(string name)
        {
            await using var db = new AppDbContext(fixture.Options);
            try { await new WorkspaceStore(db).ReserveAsync(s.User, new(s.Root, name, 8, null, null, null), name, TestContext.Current.CancellationToken); return true; }
            catch (RuleException e) when (e.Code == "quota_exceeded") { return false; }
        }
        var result = await Task.WhenAll(Reserve("a"), Reserve("b")); Assert.Single(result, x => x);
        await using var verify = new AppDbContext(fixture.Options); Assert.Equal(8, (await verify.Drives.SingleAsync(x => x.Id == s.Drive, TestContext.Current.CancellationToken)).ReservedBytes);
    }
    [Fact]
    public async Task AncestorTrashBlocksDirectDescendantLookup()
    {
        var s = await SeedAsync(); await using var db = new AppDbContext(fixture.Options); var store = new WorkspaceStore(db);
        var folder = await store.CreateFolderAsync(s.User, s.Root, "Parent", TestContext.Current.CancellationToken);
        var child = await store.CreateFolderAsync(s.User, folder.Id, "Child", TestContext.Current.CancellationToken);
        await store.MutateAsync(s.User, folder.Id, folder.Revision, "trash", null, null, TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<RuleException>(() => store.GetEntryAsync(s.User, child.Id, TestContext.Current.CancellationToken)); Assert.Equal(404, error.Status);
    }
    [Fact]
    public async Task UnrelatedUserCannotReadOrMutateKnownIds()
    {
        var a = await SeedAsync(); var b = await SeedAsync(); await using var db = new AppDbContext(fixture.Options); var store = new WorkspaceStore(db);
        var folder = await store.CreateFolderAsync(a.User, a.Root, "Private", TestContext.Current.CancellationToken);
        Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => store.GetEntryAsync(b.User, folder.Id, TestContext.Current.CancellationToken))).Status);
    }
    [Fact]
    public async Task MoveCannotCreateCycle()
    {
        var s = await SeedAsync(); await using var db = new AppDbContext(fixture.Options); var store = new WorkspaceStore(db);
        var parent = await store.CreateFolderAsync(s.User, s.Root, "P", TestContext.Current.CancellationToken); var child = await store.CreateFolderAsync(s.User, parent.Id, "C", TestContext.Current.CancellationToken);
        Assert.Equal("folder_cycle", (await Assert.ThrowsAsync<RuleException>(() => store.MutateAsync(s.User, parent.Id, parent.Revision, "move", null, child.Id, TestContext.Current.CancellationToken))).Code);
    }
}


