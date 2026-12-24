namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>Codes of the Job use cases that are not domain codes (backup.md 5.2 and 7.1). The common ones keep their catalog value.</summary>
public static class JobErrorCodes
{
    public const string DeviceNotFound = "device_not_found";
    public const string DeviceNotActive = "device_not_active";
    public const string JobNotFound = "job_not_found";
    public const string JobDisabled = "job_disabled";
    public const string JobNameTaken = "job_name_taken";
    public const string JobLimitReached = "job_limit_reached";
    public const string NodeNotFound = "node_not_found";
    public const string NodeActionDenied = "node_action_denied";
    public const string RevisionRequired = "revision_required";
    public const string RevisionMismatch = "revision_mismatch";
    public const string RunNotFound = "run_not_found";
    public const string InvalidCursor = "invalid_cursor";
    public const string RunNotManageable = "run_not_manageable";
    public const string UserNotManageable = "user_not_manageable";
    public const string RunNotActive = "run_not_active";
    public const string InvalidClientPath = "invalid_client_path";
    public const string RunLimitExceeded = "run_limit_exceeded";
    public const string JobTargetUnavailable = "job_target_unavailable";
    public const string JobNotAuthorized = "job_not_authorized";
    public const string InteractiveSessionRequired = "interactive_session_required";
    public const string BackupBusy = "backup_busy";
    public const string PlanClosed = "plan_closed";
    public const string BatchIdReused = "batch_id_reused";
    public const string BatchTooLarge = "batch_too_large";
    public const string PlanTooLarge = "plan_too_large";
    public const string InvalidBatch = "invalid_batch";
    public const string PlanIncomplete = "plan_incomplete";
    public const string PlanNotFinished = "plan_not_finished";
    public const string QuotaExceeded = "quota_exceeded";
    public const string SpaceDeleting = "space_deleting";
    public const string EntryNotReplannable = "entry_not_replannable";
    public const string EntryNotFound = "entry_not_found";
    public const string PendingDeletionNotFound = "pending_deletion_not_found";
    public const string PendingDeletionNotPending = "pending_deletion_not_pending";
    public const string ConfirmationRequired = "confirmation_required";

    /// <summary>A malformed body (an out-of-range enumeration value such as an unknown <c>deleteMode</c>).</summary>
    public const string InvalidRequest = "invalid_request";
    public const string InvalidBandwidthLimit = "invalid_bandwidth_limit";
    public const string DeviceSettingsNotManageable = "device_settings_not_manageable";
}
