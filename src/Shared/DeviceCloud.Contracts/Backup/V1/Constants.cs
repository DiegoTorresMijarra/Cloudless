namespace DeviceCloud.Contracts.Backup.V1;

public static class ProtocolHeaders
{
    public const string Protocol = "DeviceCloud-Protocol";
    public const string ProtocolMin = "DeviceCloud-Protocol-Min";
    public const string ProtocolMax = "DeviceCloud-Protocol-Max";
    public const string UploadResult = "DeviceCloud-Upload-Result";
    public const string Agent = "DeviceCloud-Agent";
}

public static class TusMetadataKeys
{
    public const string UploadId = "uploadId";
    public const string RunId = "runId";
    public const string NodePath = "nodePath";
    public const string Sha256 = "sha256";
    public const string Size = "size";
    public const string Mtime = "mtime";
}

public static class FileEntryResults
{
    public const string Unchanged = "unchanged";
    public const string Link = "link";
    public const string Upload = "upload";
    public const string Error = "error";
}

public static class DeletionEntryResults
{
    public const string Accepted = "accepted";
    public const string IgnoredKeepMode = "ignored_keep_mode";
    public const string IgnoredConflictsWithFile = "ignored_conflicts_with_file";
    public const string Error = "error";
}

/// <summary>Per-entry error and warning codes of a manifest batch (protocolo-backup.md 4.5).</summary>
public static class ManifestEntryErrorCodes
{
    public const string InvalidPath = "invalid_path";
    public const string InvalidName = "invalid_name";
    public const string UnknownSource = "unknown_source";
    public const string DuplicateEntry = "duplicate_entry";
    public const string NameConflict = "name_conflict";
    public const string InvalidSize = "invalid_size";
    public const string InvalidMtime = "invalid_mtime";
    public const string InvalidHash = "invalid_hash";
    public const string MaxDepthExceeded = "max_depth_exceeded";
    public const string FutureMtime = "future_mtime";
}

/// <summary>Request-level error codes of the E4 protocol (protocolo-backup.md 5, plus 4.10).</summary>
public static class ProtocolErrorCodes
{
    public const string ProtocolUnsupported = "protocol_unsupported";
    public const string DeviceSessionRequired = "device_session_required";
    public const string RateLimited = "rate_limited";
    public const string RunLimitExceeded = "run_limit_exceeded";
    public const string JobNotFound = "job_not_found";
    public const string RunNotFound = "run_not_found";
    public const string EntryNotFound = "entry_not_found";
    public const string UploadNotFound = "upload_not_found";
    public const string JobDisabled = "job_disabled";
    public const string JobTargetUnavailable = "job_target_unavailable";
    public const string JobNotAuthorized = "job_not_authorized";
    public const string RunNotActive = "run_not_active";
    public const string PlanClosed = "plan_closed";
    public const string PlanNotFinished = "plan_not_finished";
    public const string PlanIncomplete = "plan_incomplete";
    public const string BatchIdReused = "batch_id_reused";
    public const string BatchTooLarge = "batch_too_large";
    public const string PlanTooLarge = "plan_too_large";
    public const string QuotaExceeded = "quota_exceeded";
    public const string SpaceDeleting = "space_deleting";
    public const string InvalidBatch = "invalid_batch";
    public const string UploadNotReady = "upload_not_ready";
    public const string UploadInProgress = "upload_in_progress";
    public const string UploadGone = "upload_gone";
    public const string HashMismatch = "hash_mismatch";
    public const string TooManyUploads = "too_many_uploads";
    public const string TooManyOpenUploads = "too_many_open_uploads";
    public const string DeviceStagingLimit = "device_staging_limit";
    public const string StagingFull = "staging_full";
    public const string BlobUnavailable = "blob_unavailable";
    public const string StorageBusy = "storage_busy";
    public const string BackupBusy = "backup_busy";
    public const string FileTooLarge = "file_too_large";
    public const string PatchTooLarge = "patch_too_large";
    public const string UploadMetadataMissing = "upload_metadata_missing";
    public const string UploadMetadataMismatch = "upload_metadata_mismatch";
    public const string UploadLengthMismatch = "upload_length_mismatch";
    // Section 4.10 (replan), not in the section 5 table.
    public const string EntryNotReplannable = "entry_not_replannable";
    public const string FileChanging = "file_changing";
    // Section 6 (issue 0148): reserved for the client that no longer finds the folder of a Source.
    public const string ClientSourceNotFound = "client_source_not_found";
}

/// <summary>Issues found by the client that it reports when it completes a run (protocol section 8.4; agente-pc.md 4.10).</summary>
public static class ClientIssueCodes
{
    public const string SourceNotFound = "client_source_not_found";
    public const string ClientSourceAccessLost = "client_source_access_lost";
    public const string SourceUnsupported = "client_source_unsupported";
    public const string SourceChanged = "client_source_changed";
    public const string SourceSuspiciousEmpty = "client_source_suspicious_empty";
    public const string Unreadable = "client_unreadable";
    public const string FileLocked = "client_file_locked";
    public const string FileChanging = "client_file_changing";
    public const string SymlinkSkipped = "client_symlink_skipped";
    public const string CloudPlaceholderSkipped = "client_cloud_placeholder_skipped";
    public const string InvalidName = "client_invalid_name";
    public const string PathTooLong = "client_path_too_long";
    public const string TooLarge = "client_too_large";

    /// <summary>The file is not copied: another one the server takes for the same name (case and NFC) is.</summary>
    public const string NameConflict = "client_name_conflict";
}
