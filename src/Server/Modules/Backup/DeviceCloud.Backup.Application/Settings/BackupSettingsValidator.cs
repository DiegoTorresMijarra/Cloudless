namespace DeviceCloud.Backup.Application.Settings;

/// <summary>Range validation of backup.md section 9; every error names the setting as <c>Backup:Name</c>.</summary>
public static class BackupSettingsValidator
{
    public static IReadOnlyList<string> Validate(BackupSettingsSnapshot s)
    {
        var errors = new List<string>();
        void Int(string name, int value, int min, int max)
        {
            if (value < min || value > max)
                errors.Add($"Backup:{name} must be between {min} and {max} (was {value}).");
        }
        void Time(string name, TimeSpan value, TimeSpan min, TimeSpan max)
        {
            if (value < min || value > max)
                errors.Add($"Backup:{name} must be between {min} and {max} (was {value}).");
        }

        Int(nameof(s.ManifestBatchMaxEntries), s.ManifestBatchMaxEntries, 100, 5000);
        Int(nameof(s.ManifestBatchMaxBytes), s.ManifestBatchMaxBytes, 64 * 1024, 8 * 1024 * 1024);
        Int(nameof(s.PlanMaxEntries), s.PlanMaxEntries, 1000, 2_000_000);
        Int(nameof(s.PathMaxChars), s.PathMaxChars, 256, 4096);
        Int(nameof(s.PathMaxSegments), s.PathMaxSegments, 8, 128);
        Int(nameof(s.ProtocolRequestsPerMinute), s.ProtocolRequestsPerMinute, 10, 6000);
        Int(nameof(s.TusRequestsPerMinute), s.TusRequestsPerMinute, 60, 60_000);
        Int(nameof(s.MaxRunsPerDevicePerDay), s.MaxRunsPerDevicePerDay, 1, 1000);
        Time(nameof(s.RunInactivityTimeout), s.RunInactivityTimeout, TimeSpan.FromMinutes(15), TimeSpan.FromDays(7));
        Time(nameof(s.MaxRunDuration), s.MaxRunDuration, TimeSpan.FromDays(1), TimeSpan.FromDays(30));
        Int(nameof(s.HashMismatchMaxAttempts), s.HashMismatchMaxAttempts, 1, 10);
        Int(nameof(s.RunIssueListMax), s.RunIssueListMax, 1000, 1000);
        Int(nameof(s.MassDeletionMaxFiles), s.MassDeletionMaxFiles, 1, 100_000);
        Int(nameof(s.MassDeletionMaxPercent), s.MassDeletionMaxPercent, 1, 100);
        Int(nameof(s.MassDeletionMinSourceFiles), s.MassDeletionMinSourceFiles, 1, 100_000);
        Time(nameof(s.FutureMTimeTolerance), s.FutureMTimeTolerance, TimeSpan.Zero, TimeSpan.FromHours(24));
        Int(nameof(s.OverdueFactor), s.OverdueFactor, 2, 20);
        Int(nameof(s.MinIntervalMinutes), s.MinIntervalMinutes, 1, 1440);
        Int(nameof(s.MaxJobsPerDevice), s.MaxJobsPerDevice, 1, 200);
        Int(nameof(s.MaxSourcesPerJob), s.MaxSourcesPerJob, 1, 200);
        Int(nameof(s.LinkBatchSize), s.LinkBatchSize, 10, 1000);
        Time(nameof(s.LinkTimeBudget), s.LinkTimeBudget, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60));
        Int(nameof(s.PendingDeletionExpiryDays), s.PendingDeletionExpiryDays, 1, 90);
        Int(nameof(s.RunEntryRetentionDays), s.RunEntryRetentionDays, 1, 365);
        Time(nameof(s.ReservationExpiryMargin), s.ReservationExpiryMargin, TimeSpan.FromMinutes(5), TimeSpan.FromHours(24));
        Time(nameof(s.ReservationExtendInterval), s.ReservationExtendInterval, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(120));
        Time(nameof(s.ActivityWriteThrottle), s.ActivityWriteThrottle, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(600));
        Time(nameof(s.LastContactWriteThrottle), s.LastContactWriteThrottle, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(600));

        var min = TimeSpan.FromMinutes(1);
        var max = TimeSpan.FromDays(7);
        var m = s.Maintenance;
        Time($"Maintenance:{nameof(m.AbandonRuns)}", m.AbandonRuns, min, max);
        Time($"Maintenance:{nameof(m.ReconcileDevices)}", m.ReconcileDevices, min, max);
        Time($"Maintenance:{nameof(m.ReconcileReservations)}", m.ReconcileReservations, min, max);
        Time($"Maintenance:{nameof(m.DetectOverdue)}", m.DetectOverdue, min, max);
        Time($"Maintenance:{nameof(m.PurgeRunEntries)}", m.PurgeRunEntries, min, max);
        Time($"Maintenance:{nameof(m.ExpirePendingDeletions)}", m.ExpirePendingDeletions, min, max);

        if (s.TransactionRetry.MaxAttempts < 1 || s.TransactionRetry.MaxAttempts > 10)
            errors.Add($"Backup:TransactionRetry:MaxAttempts must be between 1 and 10 (was {s.TransactionRetry.MaxAttempts}).");
        return errors;
    }
}
