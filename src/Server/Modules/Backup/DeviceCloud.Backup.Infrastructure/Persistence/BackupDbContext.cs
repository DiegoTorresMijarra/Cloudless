using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DeviceCloud.Backup.Infrastructure;

/// <summary>The <c>backup</c> schema (backup.md section 7). Only this module reads or writes these tables.</summary>
public sealed class BackupDbContext(DbContextOptions<BackupDbContext> options) : DbContext(options)
{
    public const string Schema = "backup";
    public const string MigrationsHistoryTable = "__ef_migrations_history";
    public const string RowVersion = "RowVersion";

    public const string JobNameIndex = BackupConstraints.JobName;
    public const string SourceNameIndex = BackupConstraints.SourceName;
    public const string ActiveRunIndex = "UX_backup_runs_JobId_Active";
    public const string EntryKeyIndex = "UX_backup_run_entries_RunId_NormalizedKey";
    public const string PendingDeletionIndex = "UX_pending_deletions_JobId_Pending";

    public DbSet<BackupJob> Jobs => Set<BackupJob>();
    public DbSet<BackupRun> Runs => Set<BackupRun>();
    public DbSet<BackupRunBatch> Batches => Set<BackupRunBatch>();
    public DbSet<BackupRunEntry> Entries => Set<BackupRunEntry>();
    public DbSet<RunIssue> Issues => Set<RunIssue>();
    public DbSet<PendingDeletion> PendingDeletions => Set<PendingDeletion>();
    public DbSet<PendingDeletionItem> PendingDeletionItems => Set<PendingDeletionItem>();
    public DbSet<DeviceBackupState> DeviceStates => Set<DeviceBackupState>();
    public DbSet<DeviceBackupSettings> DeviceBackupSettings => Set<DeviceBackupSettings>();
    public DbSet<BackupMaintenanceRun> MaintenanceRuns => Set<BackupMaintenanceRun>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) => BackupConverters.Register(configurationBuilder);

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(Schema);

        model.Entity<BackupJob>(b =>
        {
            b.ToTable("backup_jobs");
            b.HasKey(j => j.Id);
            b.Ignore(j => j.IsDeleted);
            b.Property(j => j.Name).HasMaxLength(200);
            b.Property(j => j.NormalizedName).HasMaxLength(200).UseCollation("C");
            b.ComplexProperty(j => j.Schedule, c =>
            {
                c.Property(s => s.Kind).HasColumnName("ScheduleKind");
                c.Property(s => s.IntervalMinutes).HasColumnName("ScheduleIntervalMinutes");
                c.Property(s => s.CronExpression).HasColumnName("ScheduleCronExpression").HasMaxLength(256);
                c.Property(s => s.TimeZoneId).HasColumnName("ScheduleTimeZoneId").HasMaxLength(100);
                c.Property(s => s.WifiOnly).HasColumnName("ScheduleWifiOnly");
                c.Property(s => s.ChargingOnly).HasColumnName("ScheduleChargingOnly");
            });
            b.Property(j => j.Filters).HasConversion<JobFiltersConverter, JobFiltersComparer>().HasColumnType("jsonb");
            b.OwnsMany(j => j.Sources, s =>
            {
                s.ToTable("job_sources");
                s.WithOwner().HasForeignKey("JobId");
                s.Property<DeviceId>("DeviceId");
                s.Property<NodeId>("DeviceRootNodeId");
                s.Property<bool>("Active");
                s.Property(x => x.Name).HasMaxLength(200);
                s.Property(x => x.NormalizedName).HasMaxLength(200).UseCollation("C");
                s.Property(x => x.ClientPath).HasMaxLength(1024);
                s.Property(x => x.Filters).HasConversion<JobFiltersConverter, JobFiltersComparer>().HasColumnType("jsonb");
                s.HasKey("JobId", nameof(JobSource.NormalizedName));
                s.HasIndex("DeviceRootNodeId", nameof(JobSource.NormalizedName)).IsUnique().HasDatabaseName(SourceNameIndex).HasFilter("\"Active\"");
            });
            b.Navigation(j => j.Sources).UsePropertyAccessMode(PropertyAccessMode.Field);
            RowVersionColumn(b);
            b.HasIndex(j => new { j.DeviceId, j.NormalizedName }).IsUnique().HasDatabaseName(JobNameIndex).HasFilter("\"DeletedAt\" IS NULL");
            b.HasIndex(j => new { j.DeviceId, j.DeletedAt });
            b.HasIndex(j => j.OwnerUserId);
        });

        model.Entity<BackupRun>(b =>
        {
            b.ToTable("backup_runs");
            b.HasKey(r => r.Id);
            b.Property(r => r.Stats).HasColumnType("jsonb");
            b.Property(r => r.EndReason).HasMaxLength(64);
            b.Property(r => r.SourceActiveFilesAtClose).HasColumnType("jsonb");
            RowVersionColumn(b);
            b.HasOne<BackupJob>().WithMany().HasForeignKey(r => r.JobId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(r => r.JobId).IsUnique().HasDatabaseName(ActiveRunIndex).HasFilter("\"State\" IN ('Planning','Uploading')");
            b.HasIndex(r => new { r.JobId, r.StartedAt });
            b.HasIndex(r => new { r.DeviceId, r.StartedAt });
            b.HasIndex(r => new { r.State, r.LastActivityAt });
        });

        model.Entity<BackupRunBatch>(b =>
        {
            b.ToTable("backup_run_batches");
            b.HasKey(x => new { x.RunId, x.BatchId });
            b.Property(x => x.RequestHash).HasColumnType("char(64)");
            b.Property(x => x.Response).HasColumnType("jsonb");
            b.HasOne<BackupRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<BackupRunEntry>(b =>
        {
            b.ToTable("backup_run_entries");
            b.HasKey(x => new { x.RunId, x.EntryId });
            b.Property(x => x.SourceName).HasMaxLength(200);
            b.Property(x => x.NormalizedKey).UseCollation("C");
            b.Property(x => x.Sha256).HasColumnType("char(64)");
            b.Property(x => x.ErrorCode).HasMaxLength(64);
            b.HasOne<BackupRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.RunId, x.NormalizedKey }).IsUnique().HasDatabaseName(EntryKeyIndex);
            b.HasIndex(x => new { x.RunId, x.State, x.Seq });
            b.HasIndex(x => x.UploadId).HasFilter("\"UploadId\" IS NOT NULL");
        });

        model.Entity<RunIssue>(b =>
        {
            b.ToTable("run_issues");
            b.HasKey(x => new { x.RunId, x.Seq });
            b.Property(x => x.Code).HasMaxLength(64);
            b.HasOne<BackupRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<PendingDeletion>(b =>
        {
            b.ToTable("pending_deletions");
            b.HasKey(x => x.Id);
            RowVersionColumn(b);
            b.HasOne<BackupJob>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<BackupRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.JobId).IsUnique().HasDatabaseName(PendingDeletionIndex).HasFilter("\"State\" = 'Pending'");
            b.HasIndex(x => new { x.State, x.ExpiresAt });
        });

        model.Entity<PendingDeletionItem>(b =>
        {
            b.ToTable("pending_deletion_items");
            b.HasKey(x => new { x.PendingDeletionId, x.Seq });
            b.Property(x => x.Outcome).HasMaxLength(32);
            b.HasOne<PendingDeletion>().WithMany().HasForeignKey(x => x.PendingDeletionId).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<DeviceBackupSettings>(b =>
        {
            b.ToTable("device_backup_settings");
            b.HasKey(x => x.DeviceId);
            b.Property(x => x.DeviceId).ValueGeneratedNever();
        });

        model.Entity<DeviceBackupState>(b =>
        {
            b.ToTable("device_backup_states");
            b.HasKey(x => x.DeviceId);
        });

        model.Entity<BackupMaintenanceRun>(b =>
        {
            b.ToTable("backup_maintenance_runs");
            b.HasKey(x => x.Id);
            b.Property(x => x.Stats).HasColumnType("jsonb");
            b.HasIndex(x => new { x.Kind, x.StartedAt });
        });
    }

    /// <summary>Keeps the denormalized columns of the job sources (Device, Device root, Active) in step with their Job.</summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        SyncSourceColumns();
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void SyncSourceColumns()
    {
        ChangeTracker.DetectChanges();
        var jobs = ChangeTracker.Entries<BackupJob>().ToDictionary(e => e.Entity.Id, e => e.Entity);
        foreach (var entry in ChangeTracker.Entries<JobSource>())
        {
            if (entry.State is EntityState.Deleted or EntityState.Detached) continue;
            if (!jobs.TryGetValue((BackupJobId)entry.Property("JobId").CurrentValue!, out var job)) continue;
            entry.Property("DeviceId").CurrentValue = job.DeviceId;
            entry.Property("DeviceRootNodeId").CurrentValue = job.DeviceRootNodeId;
            entry.Property("Active").CurrentValue = !job.IsDeleted;
        }
    }

    /// <summary><c>RowVersion</c> is not part of the domain: a shadow property mapped to the system column xmin.</summary>
    private static void RowVersionColumn<T>(EntityTypeBuilder<T> b) where T : class =>
        b.Property<uint>(RowVersion).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
}

internal sealed class BackupDbContextFactory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<BackupDbContext>
{
    public BackupDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<BackupDbContext>()
            .UseNpgsql("Host=localhost;Database=design_time_only", n => n.MigrationsHistoryTable(BackupDbContext.MigrationsHistoryTable, BackupDbContext.Schema))
            .Options);
}
