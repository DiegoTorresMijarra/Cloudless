namespace DeviceCloud.Backup.Contracts;

/// <summary>The audit actions of backup.md section 8.2.</summary>
public static class BackupAuditActions
{
    public const string JobCreated = "backup.job.created";
    public const string JobUpdated = "backup.job.updated";
    public const string JobDeleted = "backup.job.deleted";
    public const string JobEnabled = "backup.job.enabled";
    public const string JobDisabled = "backup.job.disabled";
    public const string JobRunRequested = "backup.job.run_requested";
    public const string RunStarted = "backup.run.started";
    public const string RunFinished = "backup.run.finished";
    public const string RunCancelledBySuperadmin = "backup.run.cancelled_by_superadmin";
    public const string DeletionPending = "backup.deletion.pending";
    public const string DeletionConfirmed = "backup.deletion.confirmed";
    public const string DeletionRejected = "backup.deletion.rejected";
    public const string DeletionExpired = "backup.deletion.expired";
    public const string AccessDenied = "backup.access.denied";
    public const string DeviceSettingsUpdated = "backup.device_settings.updated";
    public const string RestoreContentRead = "backup.restore.content_read";
}
