using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DeviceCloud.Ingest.Infrastructure;

/// <summary>One run of a periodic job of the module (ingest.md 2.1). Written by the Jobs adapter (0117).</summary>
public sealed class IngestMaintenanceRun
{
    public Guid Id { get; set; }
    public IngestMaintenanceKind Kind { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string Status { get; set; } = "";
    public string Stats { get; set; } = "{}";
}

/// <summary>The <c>ingest</c> schema (ingest.md section 2). Only this module reads or writes these tables.</summary>
public sealed class IngestDbContext(DbContextOptions<IngestDbContext> options) : DbContext(options)
{
    public const string Schema = "ingest";
    public const string MigrationsHistoryTable = "__ef_migrations_history";
    public const string RowVersion = "RowVersion";

    public const string CorrelationGrantIndex = "UX_uploads_CorrelationId_GrantKey";
    public const string TusResourceIndex = "UX_uploads_TusResourceId";
    public const string DeviceStateIndex = "IX_uploads_DeviceId_State";
    public const string UserKindStateIndex = "IX_uploads_UserId_Kind_State";
    public const string CorrelationStateIndex = "IX_uploads_CorrelationId_State";
    public const string StateActivityIndex = "IX_uploads_State_LastActivityAt";

    public DbSet<Upload> Uploads => Set<Upload>();
    public DbSet<IngestMaintenanceRun> MaintenanceRuns => Set<IngestMaintenanceRun>();

    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        c.Properties<UploadId>().HaveConversion<UploadIdConverter>();
        c.Properties<TusResourceId>().HaveConversion<TusResourceIdConverter>();
        c.Properties<StagingKey>().HaveConversion<StagingKeyConverter>();
        c.Properties<FinalizeToken>().HaveConversion<FinalizeTokenConverter>();
        c.Properties<DeviceId>().HaveConversion<DeviceIdConverter>();
        c.Properties<UserId>().HaveConversion<UserIdConverter>();
        c.Properties<NodeId>().HaveConversion<NodeIdConverter>();
        c.Properties<CorrelationId>().HaveConversion<CorrelationIdConverter>();
        c.Properties<QuotaReservationId>().HaveConversion<QuotaReservationIdConverter>();
        c.Properties<UploadState>().HaveConversion<string>().HaveMaxLength(32);
        c.Properties<UploadResult>().HaveConversion<string>().HaveMaxLength(32);
        c.Properties<IngestMaintenanceKind>().HaveConversion<string>().HaveMaxLength(32);
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(Schema);

        model.Entity<Upload>(b =>
        {
            b.ToTable("uploads");
            b.HasKey(u => u.Id);
            b.Ignore(u => u.IsTerminal);
            b.Property(u => u.Id).HasMaxLength(22).UseCollation("C");
            b.Property(u => u.GrantKey).HasMaxLength(200).UseCollation("C");
            b.Property(u => u.RelativeDirectory).HasMaxLength(4096);
            b.Property(u => u.FileName).HasMaxLength(1024);
            b.Property(u => u.NodePath).HasMaxLength(4096);
            b.Property(u => u.Sha256).HasColumnType("char(64)");
            b.Property(u => u.ComputedSha256).HasColumnType("char(64)");
            // The default is what the migration writes into the backup uploads that already existed.
            b.Property(u => u.Kind).HasConversion<string>().HasMaxLength(16).HasDefaultValue(UploadKind.Backup).HasSentinel((UploadKind)(-1));
            b.Property(u => u.NamePolicy).HasConversion<string>().HasMaxLength(32);
            b.Property(u => u.FinalName).HasMaxLength(1024);
            b.Property(u => u.TusResourceId).HasMaxLength(22).UseCollation("C");
            b.Property(u => u.StagingKey).HasMaxLength(22).UseCollation("C");
            b.Property(u => u.FinalizeToken).HasMaxLength(22).UseCollation("C");
            b.Property(u => u.CancelReason).HasMaxLength(64);
            b.Property(u => u.FailureCode).HasMaxLength(64);
            RowVersionColumn(b);
            b.HasIndex(u => new { u.CorrelationId, u.GrantKey }, CorrelationGrantIndex).IsUnique();
            b.HasIndex(u => u.TusResourceId, TusResourceIndex).IsUnique().HasFilter("\"TusResourceId\" IS NOT NULL");
            b.HasIndex(u => new { u.DeviceId, u.State }, DeviceStateIndex);
            b.HasIndex(u => new { u.UserId, u.Kind, u.State }, UserKindStateIndex);
            b.HasIndex(u => new { u.CorrelationId, u.State }, CorrelationStateIndex);
            b.HasIndex(u => new { u.State, u.LastActivityAt }, StateActivityIndex);
        });

        model.Entity<IngestMaintenanceRun>(b =>
        {
            b.ToTable("ingest_maintenance_runs");
            b.HasKey(r => r.Id);
            b.Property(r => r.Status).HasMaxLength(32);
            b.Property(r => r.Stats).HasColumnType("jsonb");
            RowVersionColumn(b);
            b.HasIndex(r => new { r.Kind, r.StartedAt });
        });
    }

    /// <summary><c>RowVersion</c> is not part of the domain: a shadow property mapped to the system column xmin.</summary>
    private static void RowVersionColumn<T>(EntityTypeBuilder<T> b) where T : class =>
        b.Property<uint>(RowVersion).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
}

internal sealed class UploadIdConverter() : ValueConverter<UploadId, string>(v => v.Value, v => new UploadId(v));
internal sealed class TusResourceIdConverter() : ValueConverter<TusResourceId, string>(v => v.Value, v => new TusResourceId(v));
internal sealed class StagingKeyConverter() : ValueConverter<StagingKey, string>(v => v.Value, v => new StagingKey(v));
internal sealed class FinalizeTokenConverter() : ValueConverter<FinalizeToken, string>(v => v.Value, v => new FinalizeToken(v));
internal sealed class DeviceIdConverter() : ValueConverter<DeviceId, Guid>(v => v.Value, v => new DeviceId(v));
internal sealed class UserIdConverter() : ValueConverter<UserId, Guid>(v => v.Value, v => new UserId(v));
internal sealed class NodeIdConverter() : ValueConverter<NodeId, Guid>(v => v.Value, v => new NodeId(v));
internal sealed class CorrelationIdConverter() : ValueConverter<CorrelationId, Guid>(v => v.Value, v => new CorrelationId(v));
internal sealed class QuotaReservationIdConverter() : ValueConverter<QuotaReservationId, Guid>(v => v.Value, v => new QuotaReservationId(v));

internal sealed class IngestDbContextFactory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<IngestDbContext>
{
    public IngestDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<IngestDbContext>()
            .UseNpgsql("Host=localhost;Database=design_time_only", n => n.MigrationsHistoryTable(IngestDbContext.MigrationsHistoryTable, IngestDbContext.Schema))
            .Options);
}
