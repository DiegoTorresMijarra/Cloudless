package app.devicecloud.engine.protocol.v1

// The constants of DeviceCloud.Contracts; `ALL` uses the names of constants.json, which the tests compare it with.

object ProtocolVersion {
    const val CURRENT = 1
    const val MINIMUM = 1
}

object ProtocolHeaders {
    const val PROTOCOL = "DeviceCloud-Protocol"
    const val PROTOCOL_MIN = "DeviceCloud-Protocol-Min"
    const val PROTOCOL_MAX = "DeviceCloud-Protocol-Max"
    const val UPLOAD_RESULT = "DeviceCloud-Upload-Result"
    const val AGENT = "DeviceCloud-Agent"

    val ALL: Map<String, String> = mapOf(
        "protocol" to PROTOCOL,
        "protocolMin" to PROTOCOL_MIN,
        "protocolMax" to PROTOCOL_MAX,
        "uploadResult" to UPLOAD_RESULT,
        "agent" to AGENT,
    )
}

object TusMetadataKeys {
    const val UPLOAD_ID = "uploadId"
    const val RUN_ID = "runId"
    const val NODE_PATH = "nodePath"
    const val SHA256 = "sha256"
    const val SIZE = "size"
    const val MTIME = "mtime"

    val ALL: Map<String, String> = mapOf(
        "uploadId" to UPLOAD_ID,
        "runId" to RUN_ID,
        "nodePath" to NODE_PATH,
        "sha256" to SHA256,
        "size" to SIZE,
        "mtime" to MTIME,
    )
}

object FileEntryResults {
    const val UNCHANGED = "unchanged"
    const val LINK = "link"
    const val UPLOAD = "upload"
    const val ERROR = "error"

    val ALL: Map<String, String> = mapOf(
        "unchanged" to UNCHANGED,
        "link" to LINK,
        "upload" to UPLOAD,
        "error" to ERROR,
    )
}

object DeletionEntryResults {
    const val ACCEPTED = "accepted"
    const val IGNORED_KEEP_MODE = "ignored_keep_mode"
    const val IGNORED_CONFLICTS_WITH_FILE = "ignored_conflicts_with_file"
    const val ERROR = "error"

    val ALL: Map<String, String> = mapOf(
        "accepted" to ACCEPTED,
        "ignoredKeepMode" to IGNORED_KEEP_MODE,
        "ignoredConflictsWithFile" to IGNORED_CONFLICTS_WITH_FILE,
        "error" to ERROR,
    )
}

object ManifestEntryErrorCodes {
    const val INVALID_PATH = "invalid_path"
    const val INVALID_NAME = "invalid_name"
    const val UNKNOWN_SOURCE = "unknown_source"
    const val DUPLICATE_ENTRY = "duplicate_entry"
    const val NAME_CONFLICT = "name_conflict"
    const val INVALID_SIZE = "invalid_size"
    const val INVALID_MTIME = "invalid_mtime"
    const val INVALID_HASH = "invalid_hash"
    const val MAX_DEPTH_EXCEEDED = "max_depth_exceeded"
    const val FUTURE_MTIME = "future_mtime"

    val ALL: Map<String, String> = mapOf(
        "invalidPath" to INVALID_PATH,
        "invalidName" to INVALID_NAME,
        "unknownSource" to UNKNOWN_SOURCE,
        "duplicateEntry" to DUPLICATE_ENTRY,
        "nameConflict" to NAME_CONFLICT,
        "invalidSize" to INVALID_SIZE,
        "invalidMtime" to INVALID_MTIME,
        "invalidHash" to INVALID_HASH,
        "maxDepthExceeded" to MAX_DEPTH_EXCEEDED,
        "futureMtime" to FUTURE_MTIME,
    )
}

object ProtocolErrorCodes {
    const val PROTOCOL_UNSUPPORTED = "protocol_unsupported"
    const val DEVICE_SESSION_REQUIRED = "device_session_required"
    const val RATE_LIMITED = "rate_limited"
    const val RUN_LIMIT_EXCEEDED = "run_limit_exceeded"
    const val JOB_NOT_FOUND = "job_not_found"
    const val RUN_NOT_FOUND = "run_not_found"
    const val ENTRY_NOT_FOUND = "entry_not_found"
    const val UPLOAD_NOT_FOUND = "upload_not_found"
    const val JOB_DISABLED = "job_disabled"
    const val JOB_TARGET_UNAVAILABLE = "job_target_unavailable"
    const val JOB_NOT_AUTHORIZED = "job_not_authorized"
    const val RUN_NOT_ACTIVE = "run_not_active"
    const val PLAN_CLOSED = "plan_closed"
    const val PLAN_NOT_FINISHED = "plan_not_finished"
    const val PLAN_INCOMPLETE = "plan_incomplete"
    const val BATCH_ID_REUSED = "batch_id_reused"
    const val BATCH_TOO_LARGE = "batch_too_large"
    const val PLAN_TOO_LARGE = "plan_too_large"
    const val QUOTA_EXCEEDED = "quota_exceeded"
    const val SPACE_DELETING = "space_deleting"
    const val INVALID_BATCH = "invalid_batch"
    const val UPLOAD_NOT_READY = "upload_not_ready"
    const val UPLOAD_IN_PROGRESS = "upload_in_progress"
    const val UPLOAD_GONE = "upload_gone"
    const val HASH_MISMATCH = "hash_mismatch"
    const val TOO_MANY_UPLOADS = "too_many_uploads"
    const val TOO_MANY_OPEN_UPLOADS = "too_many_open_uploads"
    const val DEVICE_STAGING_LIMIT = "device_staging_limit"
    const val STAGING_FULL = "staging_full"
    const val BLOB_UNAVAILABLE = "blob_unavailable"
    const val STORAGE_BUSY = "storage_busy"
    const val BACKUP_BUSY = "backup_busy"
    const val FILE_TOO_LARGE = "file_too_large"
    const val PATCH_TOO_LARGE = "patch_too_large"
    const val UPLOAD_METADATA_MISSING = "upload_metadata_missing"
    const val UPLOAD_METADATA_MISMATCH = "upload_metadata_mismatch"
    const val UPLOAD_LENGTH_MISMATCH = "upload_length_mismatch"
    const val ENTRY_NOT_REPLANNABLE = "entry_not_replannable"
    const val FILE_CHANGING = "file_changing"
    const val CLIENT_SOURCE_NOT_FOUND = "client_source_not_found"

    val ALL: Map<String, String> = mapOf(
        "protocolUnsupported" to PROTOCOL_UNSUPPORTED,
        "deviceSessionRequired" to DEVICE_SESSION_REQUIRED,
        "rateLimited" to RATE_LIMITED,
        "runLimitExceeded" to RUN_LIMIT_EXCEEDED,
        "jobNotFound" to JOB_NOT_FOUND,
        "runNotFound" to RUN_NOT_FOUND,
        "entryNotFound" to ENTRY_NOT_FOUND,
        "uploadNotFound" to UPLOAD_NOT_FOUND,
        "jobDisabled" to JOB_DISABLED,
        "jobTargetUnavailable" to JOB_TARGET_UNAVAILABLE,
        "jobNotAuthorized" to JOB_NOT_AUTHORIZED,
        "runNotActive" to RUN_NOT_ACTIVE,
        "planClosed" to PLAN_CLOSED,
        "planNotFinished" to PLAN_NOT_FINISHED,
        "planIncomplete" to PLAN_INCOMPLETE,
        "batchIdReused" to BATCH_ID_REUSED,
        "batchTooLarge" to BATCH_TOO_LARGE,
        "planTooLarge" to PLAN_TOO_LARGE,
        "quotaExceeded" to QUOTA_EXCEEDED,
        "spaceDeleting" to SPACE_DELETING,
        "invalidBatch" to INVALID_BATCH,
        "uploadNotReady" to UPLOAD_NOT_READY,
        "uploadInProgress" to UPLOAD_IN_PROGRESS,
        "uploadGone" to UPLOAD_GONE,
        "hashMismatch" to HASH_MISMATCH,
        "tooManyUploads" to TOO_MANY_UPLOADS,
        "tooManyOpenUploads" to TOO_MANY_OPEN_UPLOADS,
        "deviceStagingLimit" to DEVICE_STAGING_LIMIT,
        "stagingFull" to STAGING_FULL,
        "blobUnavailable" to BLOB_UNAVAILABLE,
        "storageBusy" to STORAGE_BUSY,
        "backupBusy" to BACKUP_BUSY,
        "fileTooLarge" to FILE_TOO_LARGE,
        "patchTooLarge" to PATCH_TOO_LARGE,
        "uploadMetadataMissing" to UPLOAD_METADATA_MISSING,
        "uploadMetadataMismatch" to UPLOAD_METADATA_MISMATCH,
        "uploadLengthMismatch" to UPLOAD_LENGTH_MISMATCH,
        "entryNotReplannable" to ENTRY_NOT_REPLANNABLE,
        "fileChanging" to FILE_CHANGING,
        "clientSourceNotFound" to CLIENT_SOURCE_NOT_FOUND,
    )
}

object ClientIssueCodes {
    const val SOURCE_NOT_FOUND = "client_source_not_found"
    const val CLIENT_SOURCE_ACCESS_LOST = "client_source_access_lost"
    const val SOURCE_UNSUPPORTED = "client_source_unsupported"
    const val SOURCE_CHANGED = "client_source_changed"
    const val SOURCE_SUSPICIOUS_EMPTY = "client_source_suspicious_empty"
    const val UNREADABLE = "client_unreadable"
    const val FILE_LOCKED = "client_file_locked"
    const val FILE_CHANGING = "client_file_changing"
    const val SYMLINK_SKIPPED = "client_symlink_skipped"
    const val CLOUD_PLACEHOLDER_SKIPPED = "client_cloud_placeholder_skipped"
    const val INVALID_NAME = "client_invalid_name"
    const val PATH_TOO_LONG = "client_path_too_long"
    const val TOO_LARGE = "client_too_large"
    const val NAME_CONFLICT = "client_name_conflict"

    val ALL: Map<String, String> = mapOf(
        "sourceNotFound" to SOURCE_NOT_FOUND,
        "clientSourceAccessLost" to CLIENT_SOURCE_ACCESS_LOST,
        "sourceUnsupported" to SOURCE_UNSUPPORTED,
        "sourceChanged" to SOURCE_CHANGED,
        "sourceSuspiciousEmpty" to SOURCE_SUSPICIOUS_EMPTY,
        "unreadable" to UNREADABLE,
        "fileLocked" to FILE_LOCKED,
        "fileChanging" to FILE_CHANGING,
        "symlinkSkipped" to SYMLINK_SKIPPED,
        "cloudPlaceholderSkipped" to CLOUD_PLACEHOLDER_SKIPPED,
        "invalidName" to INVALID_NAME,
        "pathTooLong" to PATH_TOO_LONG,
        "tooLarge" to TOO_LARGE,
        "nameConflict" to NAME_CONFLICT,
    )
}

object UploadResults {
    const val CREATED = "created"
    const val UNCHANGED = "unchanged"
    const val SUPERSEDED = "superseded"

    val ALL: Map<String, String> = mapOf(
        "created" to CREATED,
        "unchanged" to UNCHANGED,
        "superseded" to SUPERSEDED,
    )
}
