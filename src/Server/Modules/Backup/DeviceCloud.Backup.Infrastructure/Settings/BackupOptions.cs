using DeviceCloud.Settings.Contracts;
using DeviceCloud.Backup.Application.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DeviceCloud.Backup.Infrastructure.Settings;

public sealed class BackupTransactionRetryOptions
{
    public int MaxAttempts { get; set; } = 3;
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(50);
}

public sealed class BackupMaintenanceOptions
{
    public TimeSpan AbandonRunsInterval { get; set; } = new BackupMaintenanceIntervals().AbandonRuns;
    public TimeSpan ReconcileDevicesInterval { get; set; } = new BackupMaintenanceIntervals().ReconcileDevices;
    public TimeSpan ReconcileReservationsInterval { get; set; } = new BackupMaintenanceIntervals().ReconcileReservations;
    public TimeSpan DetectOverdueInterval { get; set; } = new BackupMaintenanceIntervals().DetectOverdue;
    public TimeSpan PurgeRunEntriesInterval { get; set; } = new BackupMaintenanceIntervals().PurgeRunEntries;
    public TimeSpan ExpirePendingDeletionsInterval { get; set; } = new BackupMaintenanceIntervals().ExpirePendingDeletions;
}

/// <summary>The <c>Backup</c> section of the configuration (environment variables <c>Backup__...</c>); defaults of backup.md section 9.</summary>
public sealed class BackupOptions
{
    public const string SectionName = "Backup";

    private static readonly BackupSettingsSnapshot D = new();

    public int ManifestBatchMaxEntries { get; set; } = D.ManifestBatchMaxEntries;
    public int ManifestBatchMaxBytes { get; set; } = D.ManifestBatchMaxBytes;
    public int PlanMaxEntries { get; set; } = D.PlanMaxEntries;
    public int PathMaxChars { get; set; } = D.PathMaxChars;
    public int PathMaxSegments { get; set; } = D.PathMaxSegments;
    public int ProtocolRequestsPerMinute { get; set; } = D.ProtocolRequestsPerMinute;
    public int TusRequestsPerMinute { get; set; } = D.TusRequestsPerMinute;
    public int RestoreRequestsPerMinute { get; set; } = D.RestoreRequestsPerMinute;
    public int MaxConcurrentRestoreDownloadsPerDevice { get; set; } = D.MaxConcurrentRestoreDownloadsPerDevice;
    public int RestoreListingPageMax { get; set; } = D.RestoreListingPageMax;
    public int AgentPackageDownloadsPerMinute { get; set; } = D.AgentPackageDownloadsPerMinute;
    public int MaxRunsPerDevicePerDay { get; set; } = D.MaxRunsPerDevicePerDay;
    public TimeSpan RunInactivityTimeout { get; set; } = D.RunInactivityTimeout;
    public TimeSpan MaxRunDuration { get; set; } = D.MaxRunDuration;
    public int HashMismatchMaxAttempts { get; set; } = D.HashMismatchMaxAttempts;
    public int MassDeletionMaxFiles { get; set; } = D.MassDeletionMaxFiles;
    public int MassDeletionMaxPercent { get; set; } = D.MassDeletionMaxPercent;
    public int MassDeletionMinSourceFiles { get; set; } = D.MassDeletionMinSourceFiles;
    public TimeSpan FutureMTimeTolerance { get; set; } = D.FutureMTimeTolerance;
    public int OverdueFactor { get; set; } = D.OverdueFactor;
    public int MinIntervalMinutes { get; set; } = D.MinIntervalMinutes;
    public int MaxJobsPerDevice { get; set; } = D.MaxJobsPerDevice;
    public int MaxSourcesPerJob { get; set; } = D.MaxSourcesPerJob;
    public int LinkBatchSize { get; set; } = D.LinkBatchSize;
    public TimeSpan LinkTimeBudget { get; set; } = D.LinkTimeBudget;
    public int PendingDeletionExpiryDays { get; set; } = D.PendingDeletionExpiryDays;
    public int RunEntryRetentionDays { get; set; } = D.RunEntryRetentionDays;
    public TimeSpan ReservationExpiryMargin { get; set; } = D.ReservationExpiryMargin;
    public TimeSpan ReservationExtendInterval { get; set; } = D.ReservationExtendInterval;
    public TimeSpan ActivityWriteThrottle { get; set; } = D.ActivityWriteThrottle;
    public TimeSpan LastContactWriteThrottle { get; set; } = D.LastContactWriteThrottle;
    public BackupMaintenanceOptions Maintenance { get; set; } = new();
    public BackupTransactionRetryOptions TransactionRetry { get; set; } = new();

    public BackupSettingsSnapshot ToSnapshot() => new()
    {
        ManifestBatchMaxEntries = ManifestBatchMaxEntries,
        ManifestBatchMaxBytes = ManifestBatchMaxBytes,
        PlanMaxEntries = PlanMaxEntries,
        PathMaxChars = PathMaxChars,
        PathMaxSegments = PathMaxSegments,
        ProtocolRequestsPerMinute = ProtocolRequestsPerMinute,
        TusRequestsPerMinute = TusRequestsPerMinute,
        RestoreRequestsPerMinute = RestoreRequestsPerMinute,
        MaxConcurrentRestoreDownloadsPerDevice = MaxConcurrentRestoreDownloadsPerDevice,
        RestoreListingPageMax = RestoreListingPageMax,
        AgentPackageDownloadsPerMinute = AgentPackageDownloadsPerMinute,
        MaxRunsPerDevicePerDay = MaxRunsPerDevicePerDay,
        RunInactivityTimeout = RunInactivityTimeout,
        MaxRunDuration = MaxRunDuration,
        HashMismatchMaxAttempts = HashMismatchMaxAttempts,
        MassDeletionMaxFiles = MassDeletionMaxFiles,
        MassDeletionMaxPercent = MassDeletionMaxPercent,
        MassDeletionMinSourceFiles = MassDeletionMinSourceFiles,
        FutureMTimeTolerance = FutureMTimeTolerance,
        OverdueFactor = OverdueFactor,
        MinIntervalMinutes = MinIntervalMinutes,
        MaxJobsPerDevice = MaxJobsPerDevice,
        MaxSourcesPerJob = MaxSourcesPerJob,
        LinkBatchSize = LinkBatchSize,
        LinkTimeBudget = LinkTimeBudget,
        PendingDeletionExpiryDays = PendingDeletionExpiryDays,
        RunEntryRetentionDays = RunEntryRetentionDays,
        ReservationExpiryMargin = ReservationExpiryMargin,
        ReservationExtendInterval = ReservationExtendInterval,
        ActivityWriteThrottle = ActivityWriteThrottle,
        LastContactWriteThrottle = LastContactWriteThrottle,
        Maintenance = new()
        {
            AbandonRuns = Maintenance.AbandonRunsInterval,
            ReconcileDevices = Maintenance.ReconcileDevicesInterval,
            ReconcileReservations = Maintenance.ReconcileReservationsInterval,
            DetectOverdue = Maintenance.DetectOverdueInterval,
            PurgeRunEntries = Maintenance.PurgeRunEntriesInterval,
            ExpirePendingDeletions = Maintenance.ExpirePendingDeletionsInterval,
        },
        TransactionRetry = new(TransactionRetry.MaxAttempts, TransactionRetry.BaseDelay),
    };
}

/// <summary>Range validation at startup; every failure names the setting as <c>Backup:Name</c>.</summary>
public sealed class BackupOptionsValidator(IServiceProviderIsService? services = null) : IValidateOptions<BackupOptions>
{
    public ValidateOptionsResult Validate(string? name, BackupOptions options)
    {
        var errors = BackupSettingsValidator.Validate(options.ToSnapshot(), includeBusiness: services?.IsService(typeof(ISettingsReader)) != true);
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>Adapter of <see cref="IBackupSettings"/>: business values from Settings, the rest from <see cref="IOptionsMonitor{TOptions}"/>.</summary>
public sealed class BackupSettings(IOptionsMonitor<BackupOptions> options, ISettingsReader? business = null) : IBackupSettings
{
    private readonly BusinessSettingsCache<BackupOptions, BackupSettingsSnapshot> _cache = new(business, o => o.ToSnapshot(), Overlay);

    public BackupSettingsSnapshot Current => _cache.Get(options.CurrentValue);

    private static BackupSettingsSnapshot Overlay(BackupSettingsSnapshot s, ISettingsSnapshot b) => s with
    {
        MassDeletionMaxFiles = b.GetInt32("Backup:MassDeletionMaxFiles"),
        MassDeletionMaxPercent = b.GetInt32("Backup:MassDeletionMaxPercent"),
        MassDeletionMinSourceFiles = b.GetInt32("Backup:MassDeletionMinSourceFiles"),
    };
}
