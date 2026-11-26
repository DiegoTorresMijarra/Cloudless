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
            b.HasIndex(e => e.At);
            b.HasIndex(e => e.Action);
        });
    }
}
