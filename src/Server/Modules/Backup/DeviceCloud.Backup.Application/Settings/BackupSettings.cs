namespace DeviceCloud.Backup.Application.Settings;

public sealed record BackupRetrySettings(int MaxAttempts = 3, TimeSpan BaseDelay = default)
{
    public TimeSpan BaseDelay { get; init; } = BaseDelay == default ? TimeSpan.FromMilliseconds(50) : BaseDelay;
}

public sealed record BackupMaintenanceIntervals
{
    public TimeSpan AbandonRuns { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan ReconcileDevices { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan ReconcileReservations { get; init; } = TimeSpan.FromHours(1);
    public TimeSpan DetectOverdue { get; init; } = TimeSpan.FromHours(1);
    public TimeSpan PurgeRunEntries { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan ExpirePendingDeletions { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>The settings of backup.md section 9 with their defaults.</summary>
public sealed record BackupSettingsSnapshot
{
    public int ManifestBatchMaxEntries { get; init; } = 1000;
    public int ManifestBatchMaxBytes { get; init; } = 1024 * 1024;
    public int PlanMaxEntries { get; init; } = 200_000;
    public int PathMaxChars { get; init; } = 1024;
    public int PathMaxSegments { get; init; } = 64;
    public int ProtocolRequestsPerMinute { get; init; } = 60;
    public int TusRequestsPerMinute { get; init; } = 600;
    public int AgentPackageDownloadsPerMinute { get; init; } = 10;
    public int RestoreRequestsPerMinute { get; init; } = 600;
    public int MaxConcurrentRestoreDownloadsPerDevice { get; init; } = 4;
    public int RestoreListingPageMax { get; init; } = 1000;
    public int MaxRunsPerDevicePerDay { get; init; } = 10;
    public TimeSpan RunInactivityTimeout { get; init; } = TimeSpan.FromHours(6);
    public TimeSpan MaxRunDuration { get; init; } = TimeSpan.FromDays(7);
    public int HashMismatchMaxAttempts { get; init; } = 3;
    public int RunIssueListMax { get; init; } = 1000;
    public int MassDeletionMaxFiles { get; init; } = 100;
    public int MassDeletionMaxPercent { get; init; } = 20;
    public int MassDeletionMinSourceFiles { get; init; } = 50;
    public TimeSpan FutureMTimeTolerance { get; init; } = TimeSpan.FromMinutes(5);
    public int OverdueFactor { get; init; } = 3;
    public int MinIntervalMinutes { get; init; } = 15;
    public int MaxJobsPerDevice { get; init; } = 20;
    public int MaxSourcesPerJob { get; init; } = 20;
    public int LinkBatchSize { get; init; } = 200;
    public TimeSpan LinkTimeBudget { get; init; } = TimeSpan.FromSeconds(20);
    public int PendingDeletionExpiryDays { get; init; } = 14;
    public int RunEntryRetentionDays { get; init; } = 30;
    public TimeSpan ReservationExpiryMargin { get; init; } = TimeSpan.FromHours(1);
    /// <summary>At most one extension of the reservation per Run in this interval (backup.md 6.12); Ingest takes the same value from the Host.</summary>
    public TimeSpan ReservationExtendInterval { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan ActivityWriteThrottle { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan LastContactWriteThrottle { get; init; } = TimeSpan.FromSeconds(60);
    public BackupMaintenanceIntervals Maintenance { get; init; } = new();
    public BackupRetrySettings TransactionRetry { get; init; } = new();
}

public interface IBackupSettings
{
    BackupSettingsSnapshot Current { get; }
}
