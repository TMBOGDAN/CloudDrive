using CloudDrive.Domain.Models.Audit;
using CloudDrive.Domain.Models.Files;
using CloudDrive.Domain.Models.Notifications;
using CloudDrive.Domain.Models.Permissions;
using CloudDrive.Domain.Models.Sharing;
using CloudDrive.Domain.Models.Storage;
using CloudDrive.Domain.Models.Versioning;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CloudDrive.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Drive> Drives => Set<Drive>();
    public DbSet<Entry> Entries => Set<Entry>();
    public DbSet<FileVersion> Versions => Set<FileVersion>();
    public DbSet<StoredObject> Objects => Set<StoredObject>();
    public DbSet<UploadSession> Uploads => Set<UploadSession>();
    public DbSet<ResourceGrant> Grants => Set<ResourceGrant>();
    public DbSet<ShareLink> Shares => Set<ShareLink>();
    public DbSet<ShareRecipient> Recipients => Set<ShareRecipient>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditEvent> Audits => Set<AuditEvent>();
    public DbSet<DriveChange> Changes => Set<DriveChange>();
    public DbSet<BackgroundJob> Jobs => Set<BackgroundJob>();
    public DbSet<SessionFamily> Families => Set<SessionFamily>();
    public DbSet<RefreshSession> RefreshSessions => Set<RefreshSession>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.Entity<IdentityRole<Guid>>().HasData(
            new IdentityRole<Guid> { Id = Guid.Parse("00000000-0000-0000-0000-000000000101"), Name = "User", NormalizedName = "USER", ConcurrencyStamp = "role-user-v1" },
            new IdentityRole<Guid> { Id = Guid.Parse("00000000-0000-0000-0000-000000000102"), Name = "Administrator", NormalizedName = "ADMINISTRATOR", ConcurrencyStamp = "role-admin-v1" },
            new IdentityRole<Guid> { Id = Guid.Parse("00000000-0000-0000-0000-000000000103"), Name = "Auditor", NormalizedName = "AUDITOR", ConcurrencyStamp = "role-auditor-v1" });
        b.Entity<EmailMessage>().ToTable("email_outbox");
        b.Entity<EntryMetadata>().ToTable("entry_metadata").HasKey(x => new { x.EntryId, x.Key });
        b.Entity<EntryMetadata>().Property(x => x.Key).HasMaxLength(64);
        b.Entity<EntryMetadata>().Property(x => x.Value).HasMaxLength(1024);
        b.Entity<EntryMetadata>().HasOne<Entry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<DriveSnapshot>().ToTable("snapshots");
        b.Entity<SnapshotEntry>().ToTable("snapshot_entries").HasKey(x => new { x.SnapshotId, x.EntryId });
        b.Entity<SnapshotEntry>().HasOne<DriveSnapshot>().WithMany().HasForeignKey(x => x.SnapshotId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<AppUser>().HasIndex(x => x.NormalizedEmail).IsUnique();
        b.Entity<AppUser>().Property(x => x.DisplayName).HasMaxLength(100);
        b.Entity<Drive>().ToTable("drives", t => t.HasCheckConstraint("ck_quota", "\"UsedBytes\" >= 0 AND \"ReservedBytes\" >= 0 AND \"UsedBytes\" + \"ReservedBytes\" <= \"QuotaBytes\""));
        b.Entity<Drive>().HasIndex(x => x.OwnerId).IsUnique();
        b.Entity<Drive>().HasOne<AppUser>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Entry>().ToTable("entries");
        b.Entity<Entry>().Property(x => x.Name).HasMaxLength(255);
        b.Entity<Entry>().Property(x => x.NormalizedName).HasMaxLength(255);
        b.Entity<Entry>().Property(x => x.MetadataJson).HasColumnType("jsonb");
        b.Entity<Entry>().HasAlternateKey(x => new { x.DriveId, x.Id });
        b.Entity<Entry>().HasOne<Drive>().WithMany().HasForeignKey(x => x.DriveId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Entry>().HasOne<Entry>().WithMany().HasForeignKey(x => new { x.DriveId, x.ParentId }).HasPrincipalKey(x => new { x.DriveId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Entry>().HasIndex(x => new { x.DriveId, x.ParentId, x.NormalizedName }).IsUnique().HasFilter("\"DeletedAt\" IS NULL AND \"ParentId\" IS NOT NULL");
        b.Entity<Entry>().HasIndex(x => x.DriveId).IsUnique().HasFilter("\"ParentId\" IS NULL");
        b.Entity<Entry>().Property(x => x.Revision).IsConcurrencyToken();
        b.Entity<FileVersion>().ToTable("versions");
        b.Entity<FileVersion>().HasIndex(x => new { x.FileId, x.Number }).IsUnique();
        b.Entity<FileVersion>().HasOne<Entry>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<FileVersion>().HasOne<StoredObject>().WithMany().HasForeignKey(x => x.ObjectId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<StoredObject>().ToTable("objects");
        b.Entity<StoredObject>().HasIndex(x => x.Key).IsUnique();
        b.Entity<StoredObject>().HasIndex(x => new { x.DriveId, x.Sha256, x.Size }).IsUnique().HasFilter("NOT \"Deleting\"");
        b.Entity<UploadSession>().ToTable("uploads");
        b.Entity<UploadSession>().HasIndex(x => new { x.ActorId, x.IdempotencyKey }).IsUnique();
        b.Entity<UploadSession>().HasIndex(x => new { x.State, x.ExpiresAt });
        b.Entity<ResourceGrant>().ToTable("grants").HasKey(x => new { x.EntryId, x.UserId });
        b.Entity<ResourceGrant>().HasOne<Entry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ResourceGrant>().HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<ShareLink>().ToTable("shares");
        b.Entity<ShareLink>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<ShareLink>().HasOne<Entry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ShareRecipient>().ToTable("recipients").HasKey(x => new { x.ShareId, x.UserId });
        b.Entity<ShareRecipient>().HasOne<ShareLink>().WithMany().HasForeignKey(x => x.ShareId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Notification>().ToTable("notifications");
        b.Entity<Notification>().HasIndex(x => new { x.UserId, x.CreatedAt });
        b.Entity<AuditEvent>().ToTable("audits");
        b.Entity<AuditEvent>().HasIndex(x => new { x.DriveId, x.OccurredAt });
        b.Entity<DriveChange>().ToTable("changes").HasKey(x => new { x.DriveId, x.Sequence });
        b.Entity<BackgroundJob>().ToTable("jobs");
        b.Entity<BackgroundJob>().HasIndex(x => new { x.Kind, x.SubjectId }).IsUnique();
        b.Entity<BackgroundJob>().HasIndex(x => new { x.Done, x.AvailableAt, x.LeaseUntil });
        b.Entity<SessionFamily>().ToTable("families");
        b.Entity<SessionFamily>().HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<RefreshSession>().ToTable("refresh_sessions");
        b.Entity<RefreshSession>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<RefreshSession>().HasOne<SessionFamily>().WithMany().HasForeignKey(x => x.FamilyId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("ConnectionStrings__Database") ?? "Host=localhost;Database=clouddrive;Username=clouddrive;Password=development-only", o => o.SetPostgresVersion(17, 0)).Options);
}
