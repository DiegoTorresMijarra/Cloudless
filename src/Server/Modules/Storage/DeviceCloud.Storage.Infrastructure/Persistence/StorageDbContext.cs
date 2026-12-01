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
    public const string RootNodeIndex = "ux_nodes_space_root";
    public const string DeviceRootIndex = "ux_nodes_active_device_root";

    internal DbSet<SpaceRow> Spaces => Set<SpaceRow>();
    internal DbSet<NodeRow> Nodes => Set<NodeRow>();
    internal DbSet<NodeClosureRow> NodeClosure => Set<NodeClosureRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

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
            b.HasIndex(n => n.SpaceId).IsUnique().HasDatabaseName(RootNodeIndex).HasFilter("\"ParentId\" IS NULL");
            b.HasIndex(n => new { n.SpaceId, n.DeviceId }).IsUnique().HasDatabaseName(DeviceRootIndex)
                .HasFilter("\"Kind\" = 'DeviceRoot' AND \"State\" = 'Active'");
            b.HasIndex(n => n.SpaceId);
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
    }

    /// <summary><c>RowVersion</c> is not part of the domain: a shadow property mapped to the system column xmin.</summary>
    private static void RowVersionColumn<T>(EntityTypeBuilder<T> b) where T : class =>
        b.Property<uint>(RowVersion).HasColumnName("xmin").HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
}
