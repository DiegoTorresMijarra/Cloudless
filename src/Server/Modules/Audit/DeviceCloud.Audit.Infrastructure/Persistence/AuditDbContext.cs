using DeviceCloud.Audit.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Audit.Infrastructure.Persistence;

/// <summary>
/// EF Core mapping of the audit entries to the PostgreSQL schema <c>audit</c> (ADR-0006). Insert-only by use: the
/// store only adds rows; no code path updates or deletes them.
/// </summary>
public sealed class AuditDbContext(DbContextOptions<AuditDbContext> options) : DbContext(options)
{
    public const string Schema = "audit";
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public DbSet<AuditEntry> Entries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<AuditEntry>(b =>
        {
            b.ToTable("audit_entries");
            b.HasKey(e => e.Id);
            b.Property(e => e.Id).ValueGeneratedNever();
            b.Property(e => e.At);
            b.Property(e => e.PrincipalType).HasMaxLength(16);
            b.Property(e => e.PrincipalId);
            b.Property(e => e.Action).HasMaxLength(128);
            b.Property(e => e.NodeId);
            b.Property(e => e.DetailsJson).HasColumnName("Details").HasColumnType("jsonb");
            b.Property(e => e.Outcome).HasMaxLength(16);
            b.Property(e => e.TargetId);
            b.Property(e => e.SourceAddress).HasMaxLength(64);
            b.Property(e => e.SpaceId);
            b.Property(e => e.PrincipalUserId);
            b.Property(e => e.AggregationKey).HasMaxLength(64);
            b.Property(e => e.WindowStart);
            b.Property(e => e.RepeatCount).HasDefaultValue(1);
            b.Property(e => e.LastAt);
            b.HasIndex(e => e.At);
            b.HasIndex(e => e.Action);
            b.HasIndex(e => new { e.SpaceId, e.At });
            b.HasIndex(e => new { e.PrincipalUserId, e.At });
            b.HasIndex(e => new { e.TargetId, e.At });
            b.HasIndex(e => new { e.AggregationKey, e.WindowStart }).IsUnique().HasFilter("\"AggregationKey\" IS NOT NULL");
        });
    }
}
