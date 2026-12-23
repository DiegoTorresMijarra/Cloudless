using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>
/// EF Core mapping of Storage to the PostgreSQL schema <c>storage</c> (ADR-0006, one schema and one migrations history per module).
/// The domain does not reference EF Core: rows, <c>xmin</c> and partial indexes live here.
/// Foreign keys stay inside the schema (decision of the PM on N1, storage.md section 6.14); there are none towards <c>identity</c>.
/// </summary>
public sealed class StorageDbContext(DbContextOptions<StorageDbContext> options) : DbContext(options)
{
    public const string Schema = "storage";
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    /// <summary>Name of the shadow property that maps PostgreSQL's <c>xmin</c> (optimistic concurrency token).</summary>
    public const string RowVersion = "RowVersion";

    public const string SpaceNameIndex = "ux_spaces_normalized_name";
    public const string PersonalSpaceIndex = "ux_spaces_personal_owner";
    public const string ActiveNodeNameIndex = "ux_nodes_active_parent_name";
    public const string ParentIndex = "ix_nodes_parent";
    public const string NameSearchIndex = "ix_nodes_name_trgm";
    public const string RootNodeIndex = "ux_nodes_space_root";
    public const string DeviceRootIndex = "ux_nodes_active_device_root";
    public const string CurrentVersionIndex = "ux_file_versions_current";

    internal DbSet<SpaceRow> Spaces => Set<SpaceRow>();
    internal DbSet<NodeRow> Nodes => Set<NodeRow>();
    internal DbSet<NodeClosureRow> NodeClosure => Set<NodeClosureRow>();
    internal DbSet<FileVersionRow> FileVersions => Set<FileVersionRow>();
    internal DbSet<DeletedIdempotencyKeyRow> DeletedIdempotencyKeys => Set<DeletedIdempotencyKeyRow>();
    internal DbSet<BlobRow> Blobs => Set<BlobRow>();
    internal DbSet<NodeVersioningOverrideRow> VersioningOverrides => Set<NodeVersioningOverrideRow>();
    internal DbSet<UserQuotaRow> UserQuotas => Set<UserQuotaRow>();
    internal DbSet<UsageCounterRow> UsageCounters => Set<UsageCounterRow>();
    internal DbSet<QuotaReservationRow> QuotaReservations => Set<QuotaReservationRow>();
    internal DbSet<MaintenanceRunRow> MaintenanceRuns => Set<MaintenanceRunRow>();
    internal DbSet<StrayObjectRow> StrayObjects => Set<StrayObjectRow>();
    internal DbSet<ThumbnailTaskRow> ThumbnailTasks => Set<ThumbnailTaskRow>();
    internal DbSet<ThumbnailRow> Thumbnails => Set<ThumbnailRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.HasPostgresExtension("pg_trgm");

        modelBuilder.Entity<SpaceRow>(b =>
        {
            b.ToTable("spaces", t => t.HasCheckConstraint("ck_spaces_quota", "\"QuotaBytes\" IS NULL OR \"QuotaBytes\" >= 0"));
            b.HasKey(s => s.Id);
            b.Property(s => s.Id).ValueGeneratedNever();
            b.Property(s => s.Name).HasMaxLength(255);
            // Ordinal comparison and ordering (storage.md section 2.3): collation "C".
            b.Property(s => s.NormalizedName).HasMaxLength(255).UseCollation("C");
            b.Property(s => s.Kind).HasConversion<string>().HasMaxLength(16);
            b.Property(s => s.State).HasConversion<string>().HasMaxLength(16);
            b.HasIndex(s => s.NormalizedName).IsUnique().HasDatabaseName(SpaceNameIndex);
            b.HasIndex(s => s.OwnerUserId).IsUnique().HasDatabaseName(PersonalSpaceIndex).HasFilter("\"Kind\" = 'Personal'");
            b.HasIndex(s => s.OwnerUserId);
            RowVersionColumn(b);
        });

        modelBuilder.Entity<NodeRow>(b =>
        {
            b.ToTable("nodes");
            b.HasKey(n => n.Id);
            b.Property(n => n.Id).ValueGeneratedNever();
            b.Property(n => n.Kind).HasConversion<string>().HasMaxLength(16);
            b.Property(n => n.State).HasConversion<string>().HasMaxLength(16);
            b.Property(n => n.Name).HasMaxLength(255);
            b.Property(n => n.NormalizedName).HasMaxLength(255).UseCollation("C");
            b.Property(n => n.TrashedByType).HasConversion<string>().HasMaxLength(16);
            b.HasOne<SpaceRow>().WithMany().HasForeignKey(n => n.SpaceId).OnDelete(DeleteBehavior.Restrict);
            // NO ACTION (checked at the end of the statement) so a purge batch can delete a parent and its children in one DELETE.
            b.HasOne<NodeRow>().WithMany().HasForeignKey(n => n.ParentId).OnDelete(DeleteBehavior.NoAction);
            // Unique name among the active children; a trashed Node does not block the name (section 2.2).
            b.HasIndex(n => new { n.ParentId, n.NormalizedName }).IsUnique().HasDatabaseName(ActiveNodeNameIndex)
                .HasFilter("\"State\" = 'Active'");
            // Plain index on the parent: the FK check of every deleted Node (purge) and the children listing need it; the partial one above only covers Active.
            b.HasIndex(n => n.ParentId).HasDatabaseName(ParentIndex);
            b.HasIndex(n => n.SpaceId).IsUnique().HasDatabaseName(RootNodeIndex).HasFilter("\"ParentId\" IS NULL");
            b.HasIndex(n => new { n.SpaceId, n.DeviceId }).IsUnique().HasDatabaseName(DeviceRootIndex)
                .HasFilter("\"Kind\" = 'DeviceRoot' AND \"State\" = 'Active'");
            b.HasIndex(n => n.SpaceId);
            // Search by name (12.3): the trigram index serves the LIKE '%term%' over the active Nodes.
            b.HasIndex(n => n.NormalizedName).HasDatabaseName(NameSearchIndex)
                .HasMethod("gin").HasOperators("gin_trgm_ops").HasFilter("\"State\" = 'Active'");
            b.HasIndex(n => n.DeviceId).HasFilter("\"DeviceId\" IS NOT NULL");
            b.HasIndex(n => n.TrashRootId).HasFilter("\"TrashRootId\" IS NOT NULL");
            RowVersionColumn(b);
        });

        modelBuilder.Entity<NodeClosureRow>(b =>
        {
            b.ToTable("node_closure");
            b.HasKey(c => new { c.AncestorId, c.DescendantId });
            b.HasOne<NodeRow>().WithMany().HasForeignKey(c => c.AncestorId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<NodeRow>().WithMany().HasForeignKey(c => c.DescendantId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(c => new { c.DescendantId, c.Depth });
        });

        modelBuilder.Entity<BlobRow>(b =>
        {
            b.ToTable("blobs", t => t.HasCheckConstraint("ck_blobs_refcount", "\"RefCount\" >= 0"));
            b.HasKey(x => x.Hash);
            b.Property(x => x.Hash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.EncryptionInfo).HasColumnType("bytea");
            // The garbage collector (issue 0063) looks for orphans, abandoned reservations and stalled deletions.
            b.HasIndex(x => x.OrphanedAt).HasFilter("\"OrphanedAt\" IS NOT NULL");
            b.HasIndex(x => x.ReservedAt).HasFilter("\"State\" = 'Pending'");
            b.HasIndex(x => x.DeletingSince).HasFilter("\"State\" = 'Deleting'");
        });

        modelBuilder.Entity<FileVersionRow>(b =>
        {
            b.ToTable("file_versions");
            b.HasKey(v => v.Id);
            b.Property(v => v.Id).ValueGeneratedNever();
            b.Property(v => v.BlobHash).HasMaxLength(64).IsFixedLength();
            b.Property(v => v.UploadedByType).HasConversion<string>().HasMaxLength(16);
            b.Property(v => v.IdempotencyKey).HasMaxLength(64);
            b.HasIndex(v => v.IdempotencyKey).IsUnique().HasDatabaseName("ux_file_versions_idempotency_key").HasFilter("\"IdempotencyKey\" IS NOT NULL");
            b.HasOne<NodeRow>().WithMany().HasForeignKey(v => v.NodeId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<BlobRow>().WithMany().HasForeignKey(v => v.BlobHash).OnDelete(DeleteBehavior.Restrict);
            // At most one current Version per File (section 2.1).
            b.HasIndex(v => v.NodeId).IsUnique().HasDatabaseName(CurrentVersionIndex).HasFilter("\"IsCurrent\"");
            b.HasIndex(v => v.NodeId);
            b.HasIndex(v => v.BlobHash);
            b.HasIndex(v => v.UploadedByUserId);
            // Possession proof of a link (issue 0103): "did this user upload a Version with this hash".
            b.HasIndex(v => new { v.BlobHash, v.UploadedByUserId });
        });

        modelBuilder.Entity<DeletedIdempotencyKeyRow>(b =>
        {
            // Written by a trigger of file_versions (migration AddFileVersionIdempotencyKey), never by the application.
            b.ToTable("deleted_idempotency_keys");
            b.HasKey(k => k.IdempotencyKey);
            b.Property(k => k.IdempotencyKey).HasMaxLength(64);
        });

        modelBuilder.Entity<NodeVersioningOverrideRow>(b =>
        {
            b.ToTable("node_versioning_overrides");
            b.HasKey(o => o.NodeId);
            b.Property(o => o.NodeId).ValueGeneratedNever();
            b.Property(o => o.SetByType).HasConversion<string>().HasMaxLength(16);
            b.HasOne<NodeRow>().WithMany().HasForeignKey(o => o.NodeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UserQuotaRow>(b =>
        {
            b.ToTable("user_quotas", t => t.HasCheckConstraint("ck_user_quotas_quota", "\"QuotaBytes\" IS NULL OR \"QuotaBytes\" >= 0"));
            b.HasKey(q => q.UserId);
            b.Property(q => q.UserId).ValueGeneratedNever();
        });

        modelBuilder.Entity<UsageCounterRow>(b =>
        {
            b.ToTable("usage_counters", t =>
            {
                t.HasCheckConstraint("ck_usage_counters_used", "\"UsedBytes\" >= 0");
                t.HasCheckConstraint("ck_usage_counters_reserved", "\"ReservedBytes\" >= 0");
                t.HasCheckConstraint("ck_usage_counters_warned", "\"WarnedThreshold\" IS NULL OR \"WarnedThreshold\" IN (80, 100)");
            });
            b.HasKey(c => new { c.ScopeType, c.ScopeId });
            b.Property(c => c.ScopeType).HasConversion<string>().HasMaxLength(16);
            b.Property(c => c.ReservedBytes).HasDefaultValue(0L);
        });

        modelBuilder.Entity<QuotaReservationRow>(b =>
        {
            b.ToTable("quota_reservations", t =>
            {
                t.HasCheckConstraint("ck_quota_reservations_bytes", "\"RemainingBytes\" >= 0 AND \"RemainingBytes\" <= \"ReservedBytes\"");
                t.HasCheckConstraint("ck_quota_reservations_reserved", "\"ReservedBytes\" > 0");
            });
            b.HasKey(r => r.Id);
            b.Property(r => r.Id).ValueGeneratedNever();
            b.Property(r => r.HolderKind).HasConversion<string>().HasMaxLength(32);
            b.Property(r => r.State).HasConversion<string>().HasMaxLength(16);
            b.Property(r => r.ReleaseReason).HasConversion<string>().HasMaxLength(16);
            // One reservation per holder: a second reserve for the same backup run finds this one (R8).
            b.HasIndex(r => new { r.HolderKind, r.HolderId }).IsUnique().HasDatabaseName("ux_quota_reservations_holder");
            b.HasIndex(r => new { r.State, r.ExpiresAt });
            b.HasIndex(r => r.SpaceId);
        });

        modelBuilder.Entity<StrayObjectRow>(b =>
        {
            b.ToTable("stray_objects");
            b.HasKey(x => x.Hash);
            b.Property(x => x.Hash).HasMaxLength(64).IsFixedLength();
            b.HasIndex(x => x.FirstSeenAt);
        });

        modelBuilder.Entity<ThumbnailTaskRow>(b =>
        {
            b.ToTable("thumbnail_tasks");
            b.HasKey(t => t.BlobHash);
            b.Property(t => t.BlobHash).HasMaxLength(64).IsFixedLength();
            b.Property(t => t.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(t => t.LastError).HasMaxLength(500);
            // The origin Blob is deleted only by the garbage collector, which deletes the task first (issue 0066).
            b.HasOne<BlobRow>().WithMany().HasForeignKey(t => t.BlobHash).OnDelete(DeleteBehavior.Restrict);
            // The worker looks for the next due task: Pending by NextAttemptAt, Processing by an expired lease.
            b.HasIndex(t => new { t.Status, t.NextAttemptAt });
        });

        modelBuilder.Entity<ThumbnailRow>(b =>
        {
            b.ToTable("thumbnails");
            b.HasKey(t => new { t.BlobHash, t.Size });
            b.Property(t => t.BlobHash).HasMaxLength(64).IsFixedLength();
            b.Property(t => t.ThumbBlobHash).HasMaxLength(64).IsFixedLength();
            b.Property(t => t.Size).HasConversion<string>().HasMaxLength(1);
            b.HasOne<BlobRow>().WithMany().HasForeignKey(t => t.BlobHash).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<BlobRow>().WithMany().HasForeignKey(t => t.ThumbBlobHash).OnDelete(DeleteBehavior.Restrict);
            // The reference count of the garbage collector counts these rows by ThumbBlobHash.
            b.HasIndex(t => t.ThumbBlobHash);
        });

        modelBuilder.Entity<MaintenanceRunRow>(b =>
        {
            b.ToTable("maintenance_runs");
            b.HasKey(r => r.Id);
            b.Property(r => r.Id).ValueGeneratedNever();
            b.Property(r => r.Kind).HasConversion<string>().HasMaxLength(32);
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(r => r.Stats).HasColumnType("jsonb");
            b.Property(r => r.ErrorCode).HasMaxLength(64);
            b.HasIndex(r => new { r.Kind, r.StartedAt });
        });
    }

    /// <summary><c>RowVersion</c> is not part of the domain: a shadow property mapped to the system column xmin.</summary>
    private static void RowVersionColumn<T>(EntityTypeBuilder<T> b) where T : class =>
        b.Property<uint>(RowVersion).HasColumnName("xmin").HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
}
