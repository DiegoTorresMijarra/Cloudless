using DeviceCloud.Authorization.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Authorization.Infrastructure.Persistence;

/// <summary>
/// EF Core mapping of Authorization to the PostgreSQL schema <c>authorization</c> (ADR-0006, one schema and one migrations history per module).
/// EF Core defines the schema and the migrations; the repositories use plain SQL so the lock order of authorization.md 7.10 is explicit.
/// There are no foreign keys towards <c>storage</c> or <c>identity</c>: node, Space and user ids are plain values, cleaned by events and
/// reconciliation (authorization.md 7.9). The domain does not reference EF Core.
/// </summary>
public sealed class AuthorizationDbContext(DbContextOptions<AuthorizationDbContext> options) : DbContext(options)
{
    public const string Schema = "authorization";
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public const string GroupNameIndex = "ux_user_groups_normalized_name";
    public const string AceUserIndex = "ux_aces_node_user";
    public const string AceGroupIndex = "ux_aces_node_group";
    public const string GroupNameConstraintText = GroupNameIndex;

    internal DbSet<UserGroupRow> Groups => Set<UserGroupRow>();
    internal DbSet<GroupMemberRow> GroupMembers => Set<GroupMemberRow>();
    internal DbSet<NodeAclRow> NodeAcls => Set<NodeAclRow>();
    internal DbSet<AceRow> Aces => Set<AceRow>();
    internal DbSet<AdminAssignmentRow> AdminAssignments => Set<AdminAssignmentRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<UserGroupRow>(b =>
        {
            b.ToTable("user_groups");
            b.HasKey(g => g.Id);
            b.Property(g => g.Id).ValueGeneratedNever();
            b.Property(g => g.Name).HasMaxLength(256);
            // Ordinal comparison (collation "C"), like the normalized names of Storage.
            b.Property(g => g.NormalizedName).HasMaxLength(256).UseCollation("C");
            b.HasIndex(g => g.NormalizedName).IsUnique().HasDatabaseName(GroupNameIndex);
            b.HasIndex(g => g.ManagedByAdminUserId).HasFilter("\"ManagedByAdminUserId\" IS NOT NULL");
        });

        modelBuilder.Entity<GroupMemberRow>(b =>
        {
            b.ToTable("group_members");
            b.HasKey(m => new { m.GroupId, m.UserId });
            b.HasOne<UserGroupRow>().WithMany().HasForeignKey(m => m.GroupId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(m => m.UserId);
        });

        modelBuilder.Entity<NodeAclRow>(b =>
        {
            b.ToTable("node_acls");
            b.HasKey(n => n.NodeId);
            b.Property(n => n.NodeId).ValueGeneratedNever();
            b.HasIndex(n => n.SpaceId);
        });

        modelBuilder.Entity<AceRow>(b =>
        {
            b.ToTable("aces", t =>
            {
                t.HasCheckConstraint("ck_aces_principal",
                    "(\"PrincipalType\" = 'User' AND \"UserId\" IS NOT NULL AND \"GroupId\" IS NULL) " +
                    "OR (\"PrincipalType\" = 'Group' AND \"GroupId\" IS NOT NULL AND \"UserId\" IS NULL)");
                // NodeActions masks (authorization.md 2.3): no action in both masks, at least one action, no bit outside the catalog (10 bits).
                t.HasCheckConstraint("ck_aces_masks",
                    "(\"Allow\" & \"Deny\") = 0 AND (\"Allow\" | \"Deny\") <> 0 AND \"Allow\" >= 0 AND \"Deny\" >= 0 AND (\"Allow\" | \"Deny\") < 1024");
            });
            b.HasKey(a => a.Id);
            b.Property(a => a.Id).ValueGeneratedNever();
            b.Property(a => a.PrincipalType).HasConversion<string>().HasMaxLength(16);
            b.HasOne<NodeAclRow>().WithMany().HasForeignKey(a => a.NodeId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<UserGroupRow>().WithMany().HasForeignKey(a => a.GroupId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(a => new { a.NodeId, a.UserId }).IsUnique().HasDatabaseName(AceUserIndex).HasFilter("\"UserId\" IS NOT NULL");
            b.HasIndex(a => new { a.NodeId, a.GroupId }).IsUnique().HasDatabaseName(AceGroupIndex).HasFilter("\"GroupId\" IS NOT NULL");
            b.HasIndex(a => a.UserId).HasFilter("\"UserId\" IS NOT NULL");
            b.HasIndex(a => a.GroupId).HasFilter("\"GroupId\" IS NOT NULL");
        });

        modelBuilder.Entity<AdminAssignmentRow>(b =>
        {
            b.ToTable("admin_assignments");
            b.HasKey(a => new { a.AdminUserId, a.TargetType, a.TargetId });
            b.Property(a => a.TargetType).HasConversion<string>().HasMaxLength(16);
            b.Property(a => a.Origin).HasConversion<string>().HasMaxLength(16);
            b.HasIndex(a => new { a.TargetType, a.TargetId });
        });
    }
}

internal sealed class UserGroupRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string NormalizedName { get; set; } = "";
    public Guid? ManagedByAdminUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedByUserId { get; set; }
}

internal sealed class GroupMemberRow
{
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public Guid AddedByUserId { get; set; }
}

internal sealed class NodeAclRow
{
    public Guid NodeId { get; set; }
    public Guid SpaceId { get; set; }
    public bool InheritanceCut { get; set; }
    public long Version { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

internal sealed class AceRow
{
    public Guid Id { get; set; }
    public Guid NodeId { get; set; }
    public AcePrincipalType PrincipalType { get; set; }
    public Guid? UserId { get; set; }
    public Guid? GroupId { get; set; }
    public int Allow { get; set; }
    public int Deny { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedByUserId { get; set; }
}

internal sealed class AdminAssignmentRow
{
    public Guid AdminUserId { get; set; }
    public AdminTargetType TargetType { get; set; }
    public Guid TargetId { get; set; }
    public DateTimeOffset AssignedAt { get; set; }
    public Guid? AssignedByUserId { get; set; }
    public AdminAssignmentOrigin Origin { get; set; }
}
