using DeviceCloud.Backup.Application.Settings;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup;

/// <summary>Issue 0106: defaults and ranges of the Backup settings (backup.md section 9).</summary>
public class BackupSettingsTests
{
    private static IReadOnlyList<string> Errors(BackupSettingsSnapshot s) => BackupSettingsValidator.Validate(s);

    [Fact]
    public void Defaults_are_valid_and_match_the_documented_values()
    {
        var s = new BackupSettingsSnapshot();
        Assert.Empty(Errors(s));
        Assert.Equal(1000, s.ManifestBatchMaxEntries);
        Assert.Equal(1024 * 1024, s.ManifestBatchMaxBytes);
        Assert.Equal(200_000, s.PlanMaxEntries);
        Assert.Equal(1024, s.PathMaxChars);
        Assert.Equal(64, s.PathMaxSegments);
        Assert.Equal(60, s.ProtocolRequestsPerMinute);
        Assert.Equal(600, s.TusRequestsPerMinute);
        Assert.Equal(10, s.AgentPackageDownloadsPerMinute);
        Assert.Equal(10, s.MaxRunsPerDevicePerDay);
        Assert.Equal(TimeSpan.FromHours(6), s.RunInactivityTimeout);
        Assert.Equal(TimeSpan.FromDays(7), s.MaxRunDuration);
        Assert.Equal(3, s.HashMismatchMaxAttempts);
        Assert.Equal(1000, s.RunIssueListMax);
        Assert.Equal(100, s.MassDeletionMaxFiles);
        Assert.Equal(20, s.MassDeletionMaxPercent);
        Assert.Equal(50, s.MassDeletionMinSourceFiles);
        Assert.Equal(TimeSpan.FromMinutes(5), s.FutureMTimeTolerance);
        Assert.Equal(3, s.OverdueFactor);
        Assert.Equal(15, s.MinIntervalMinutes);
        Assert.Equal(20, s.MaxJobsPerDevice);
        Assert.Equal(20, s.MaxSourcesPerJob);
        Assert.Equal(200, s.LinkBatchSize);
        Assert.Equal(TimeSpan.FromSeconds(20), s.LinkTimeBudget);
        Assert.Equal(14, s.PendingDeletionExpiryDays);
        Assert.Equal(30, s.RunEntryRetentionDays);
        Assert.Equal(TimeSpan.FromHours(1), s.ReservationExpiryMargin);
        Assert.Equal(TimeSpan.FromMinutes(15), s.ReservationExtendInterval);
        Assert.Equal(TimeSpan.FromSeconds(60), s.ActivityWriteThrottle);
        Assert.Equal(TimeSpan.FromSeconds(60), s.LastContactWriteThrottle);
        Assert.Equal(3, s.TransactionRetry.MaxAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(50), s.TransactionRetry.BaseDelay);
    }

    private static readonly BackupSettingsSnapshot V = new();

    // Each row: setting name, snapshot just below the range, snapshot just above it (null = unbounded side).
    public static TheoryData<string, int, int> IntRanges => new()
    {
        { nameof(BackupSettingsSnapshot.ManifestBatchMaxEntries), 100, 5000 },
        { nameof(BackupSettingsSnapshot.ManifestBatchMaxBytes), 64 * 1024, 8 * 1024 * 1024 },
        { nameof(BackupSettingsSnapshot.PlanMaxEntries), 1000, 2_000_000 },
        { nameof(BackupSettingsSnapshot.PathMaxChars), 256, 4096 },
        { nameof(BackupSettingsSnapshot.PathMaxSegments), 8, 128 },
        { nameof(BackupSettingsSnapshot.ProtocolRequestsPerMinute), 10, 6000 },
        { nameof(BackupSettingsSnapshot.TusRequestsPerMinute), 60, 60_000 },
        { nameof(BackupSettingsSnapshot.AgentPackageDownloadsPerMinute), 1, 600 },
        { nameof(BackupSettingsSnapshot.MaxRunsPerDevicePerDay), 1, 1000 },
        { nameof(BackupSettingsSnapshot.HashMismatchMaxAttempts), 1, 10 },
        { nameof(BackupSettingsSnapshot.MassDeletionMaxFiles), 1, 100_000 },
        { nameof(BackupSettingsSnapshot.MassDeletionMaxPercent), 1, 100 },
        { nameof(BackupSettingsSnapshot.MassDeletionMinSourceFiles), 1, 100_000 },
        { nameof(BackupSettingsSnapshot.OverdueFactor), 2, 20 },
        { nameof(BackupSettingsSnapshot.MinIntervalMinutes), 1, 1440 },
        { nameof(BackupSettingsSnapshot.MaxJobsPerDevice), 1, 200 },
        { nameof(BackupSettingsSnapshot.MaxSourcesPerJob), 1, 200 },
        { nameof(BackupSettingsSnapshot.LinkBatchSize), 10, 1000 },
        { nameof(BackupSettingsSnapshot.PendingDeletionExpiryDays), 1, 90 },
        { nameof(BackupSettingsSnapshot.RunEntryRetentionDays), 1, 365 },
    };

    private static BackupSettingsSnapshot WithInt(string name, int value) => name switch
    {
        nameof(BackupSettingsSnapshot.ManifestBatchMaxEntries) => V with { ManifestBatchMaxEntries = value },
        nameof(BackupSettingsSnapshot.ManifestBatchMaxBytes) => V with { ManifestBatchMaxBytes = value },
        nameof(BackupSettingsSnapshot.PlanMaxEntries) => V with { PlanMaxEntries = value },
        nameof(BackupSettingsSnapshot.PathMaxChars) => V with { PathMaxChars = value },
        nameof(BackupSettingsSnapshot.PathMaxSegments) => V with { PathMaxSegments = value },
        nameof(BackupSettingsSnapshot.ProtocolRequestsPerMinute) => V with { ProtocolRequestsPerMinute = value },
        nameof(BackupSettingsSnapshot.TusRequestsPerMinute) => V with { TusRequestsPerMinute = value },
        nameof(BackupSettingsSnapshot.AgentPackageDownloadsPerMinute) => V with { AgentPackageDownloadsPerMinute = value },
        nameof(BackupSettingsSnapshot.MaxRunsPerDevicePerDay) => V with { MaxRunsPerDevicePerDay = value },
        nameof(BackupSettingsSnapshot.HashMismatchMaxAttempts) => V with { HashMismatchMaxAttempts = value },
        nameof(BackupSettingsSnapshot.MassDeletionMaxFiles) => V with { MassDeletionMaxFiles = value },
        nameof(BackupSettingsSnapshot.MassDeletionMaxPercent) => V with { MassDeletionMaxPercent = value },
        nameof(BackupSettingsSnapshot.MassDeletionMinSourceFiles) => V with { MassDeletionMinSourceFiles = value },
        nameof(BackupSettingsSnapshot.OverdueFactor) => V with { OverdueFactor = value },
        nameof(BackupSettingsSnapshot.MinIntervalMinutes) => V with { MinIntervalMinutes = value },
        nameof(BackupSettingsSnapshot.MaxJobsPerDevice) => V with { MaxJobsPerDevice = value },
        nameof(BackupSettingsSnapshot.MaxSourcesPerJob) => V with { MaxSourcesPerJob = value },
        nameof(BackupSettingsSnapshot.LinkBatchSize) => V with { LinkBatchSize = value },
        nameof(BackupSettingsSnapshot.PendingDeletionExpiryDays) => V with { PendingDeletionExpiryDays = value },
        nameof(BackupSettingsSnapshot.RunEntryRetentionDays) => V with { RunEntryRetentionDays = value },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    // Escenario: Backup:ManifestBatchMaxEntries = 0 -> the error names the setting.
    [Theory]
    [MemberData(nameof(IntRanges))]
    public void Integer_settings_reject_values_outside_their_range_and_name_the_setting(string name, int min, int max)
    {
        Assert.Empty(Errors(WithInt(name, min)));
        Assert.Empty(Errors(WithInt(name, max)));
        Assert.Contains(Errors(WithInt(name, min - 1)), e => e.Contains($"Backup:{name}", StringComparison.Ordinal));
        Assert.Contains(Errors(WithInt(name, max + 1)), e => e.Contains($"Backup:{name}", StringComparison.Ordinal));
    }

    [Fact]
    public void ManifestBatchMaxEntries_zero_is_rejected_with_its_name() =>
        Assert.Contains(Errors(V with { ManifestBatchMaxEntries = 0 }), e => e.Contains("Backup:ManifestBatchMaxEntries", StringComparison.Ordinal));

    public static TheoryData<string, TimeSpan, TimeSpan> TimeRanges => new()
    {
        { nameof(BackupSettingsSnapshot.RunInactivityTimeout), TimeSpan.FromMinutes(15), TimeSpan.FromDays(7) },
        { nameof(BackupSettingsSnapshot.MaxRunDuration), TimeSpan.FromDays(1), TimeSpan.FromDays(30) },
        { nameof(BackupSettingsSnapshot.FutureMTimeTolerance), TimeSpan.Zero, TimeSpan.FromHours(24) },
        { nameof(BackupSettingsSnapshot.LinkTimeBudget), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60) },
        { nameof(BackupSettingsSnapshot.ReservationExpiryMargin), TimeSpan.FromMinutes(5), TimeSpan.FromHours(24) },
        { nameof(BackupSettingsSnapshot.ReservationExtendInterval), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(120) },
        { nameof(BackupSettingsSnapshot.ActivityWriteThrottle), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(600) },
        { nameof(BackupSettingsSnapshot.LastContactWriteThrottle), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(600) },
    };

    private static BackupSettingsSnapshot WithTime(string name, TimeSpan value) => name switch
    {
        nameof(BackupSettingsSnapshot.RunInactivityTimeout) => V with { RunInactivityTimeout = value },
        nameof(BackupSettingsSnapshot.MaxRunDuration) => V with { MaxRunDuration = value },
        nameof(BackupSettingsSnapshot.FutureMTimeTolerance) => V with { FutureMTimeTolerance = value },
        nameof(BackupSettingsSnapshot.LinkTimeBudget) => V with { LinkTimeBudget = value },
        nameof(BackupSettingsSnapshot.ReservationExpiryMargin) => V with { ReservationExpiryMargin = value },
        nameof(BackupSettingsSnapshot.ReservationExtendInterval) => V with { ReservationExtendInterval = value },
        nameof(BackupSettingsSnapshot.ActivityWriteThrottle) => V with { ActivityWriteThrottle = value },
        nameof(BackupSettingsSnapshot.LastContactWriteThrottle) => V with { LastContactWriteThrottle = value },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(TimeRanges))]
    public void Duration_settings_reject_values_outside_their_range_and_name_the_setting(string name, TimeSpan min, TimeSpan max)
    {
        Assert.Empty(Errors(WithTime(name, min)));
        Assert.Empty(Errors(WithTime(name, max)));
        var below = min - TimeSpan.FromMilliseconds(1);
        Assert.Contains(Errors(WithTime(name, below)), e => e.Contains($"Backup:{name}", StringComparison.Ordinal));
        Assert.Contains(Errors(WithTime(name, max + TimeSpan.FromMilliseconds(1))), e => e.Contains($"Backup:{name}", StringComparison.Ordinal));
    }

    [Fact]
    public void RunIssueListMax_is_fixed_at_1000() =>
        Assert.Contains(Errors(V with { RunIssueListMax = 999 }), e => e.Contains("Backup:RunIssueListMax", StringComparison.Ordinal));

    [Fact]
    public void Maintenance_intervals_must_be_between_one_minute_and_seven_days()
    {
        Assert.Contains(Errors(V with { Maintenance = new() { AbandonRuns = TimeSpan.FromSeconds(59) } }), e => e.Contains("Backup:Maintenance:AbandonRuns", StringComparison.Ordinal));
        Assert.Contains(Errors(V with { Maintenance = new() { PurgeRunEntries = TimeSpan.FromDays(8) } }), e => e.Contains("Backup:Maintenance:PurgeRunEntries", StringComparison.Ordinal));
        Assert.Empty(Errors(V with { Maintenance = new() { DetectOverdue = TimeSpan.FromMinutes(1), ExpirePendingDeletions = TimeSpan.FromDays(7) } }));
    }

    [Fact]
    public void Several_errors_are_all_reported() =>
        Assert.Equal(2, Errors(V with { PathMaxChars = 1, OverdueFactor = 1 }).Count);
}
