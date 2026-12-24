package app.devicecloud.engine.protocol

import app.devicecloud.engine.protocol.v1.ProtocolErrorCodes
import app.devicecloud.engine.protocol.v1.ProtocolException

/**
 * What a [ProtocolException] means (protocolo-backup.md §5): by its code, and by its HTTP status when the code is absent or
 * unknown to this client. [code] is null for the meanings that only a status gives.
 */
enum class ProtocolFailure(val code: String? = null) {
    PROTOCOL_UNSUPPORTED(ProtocolErrorCodes.PROTOCOL_UNSUPPORTED),
    DEVICE_SESSION_REQUIRED(ProtocolErrorCodes.DEVICE_SESSION_REQUIRED),
    RATE_LIMITED(ProtocolErrorCodes.RATE_LIMITED),
    RUN_LIMIT_EXCEEDED(ProtocolErrorCodes.RUN_LIMIT_EXCEEDED),
    JOB_NOT_FOUND(ProtocolErrorCodes.JOB_NOT_FOUND),
    RUN_NOT_FOUND(ProtocolErrorCodes.RUN_NOT_FOUND),
    ENTRY_NOT_FOUND(ProtocolErrorCodes.ENTRY_NOT_FOUND),
    UPLOAD_NOT_FOUND(ProtocolErrorCodes.UPLOAD_NOT_FOUND),
    JOB_DISABLED(ProtocolErrorCodes.JOB_DISABLED),
    JOB_TARGET_UNAVAILABLE(ProtocolErrorCodes.JOB_TARGET_UNAVAILABLE),
    JOB_NOT_AUTHORIZED(ProtocolErrorCodes.JOB_NOT_AUTHORIZED),
    RUN_NOT_ACTIVE(ProtocolErrorCodes.RUN_NOT_ACTIVE),
    PLAN_CLOSED(ProtocolErrorCodes.PLAN_CLOSED),
    PLAN_NOT_FINISHED(ProtocolErrorCodes.PLAN_NOT_FINISHED),
    PLAN_INCOMPLETE(ProtocolErrorCodes.PLAN_INCOMPLETE),
    ENTRY_NOT_REPLANNABLE(ProtocolErrorCodes.ENTRY_NOT_REPLANNABLE),
    BATCH_ID_REUSED(ProtocolErrorCodes.BATCH_ID_REUSED),
    BATCH_TOO_LARGE(ProtocolErrorCodes.BATCH_TOO_LARGE),
    PLAN_TOO_LARGE(ProtocolErrorCodes.PLAN_TOO_LARGE),
    QUOTA_EXCEEDED(ProtocolErrorCodes.QUOTA_EXCEEDED),
    SPACE_DELETING(ProtocolErrorCodes.SPACE_DELETING),
    INVALID_BATCH(ProtocolErrorCodes.INVALID_BATCH),
    UPLOAD_NOT_READY(ProtocolErrorCodes.UPLOAD_NOT_READY),
    UPLOAD_IN_PROGRESS(ProtocolErrorCodes.UPLOAD_IN_PROGRESS),
    UPLOAD_GONE(ProtocolErrorCodes.UPLOAD_GONE),
    UPLOAD_FINALIZING("upload_finalizing"),
    UPLOAD_NOT_RECEIVED("upload_not_received"),
    HASH_MISMATCH(ProtocolErrorCodes.HASH_MISMATCH),
    TOO_MANY_UPLOADS(ProtocolErrorCodes.TOO_MANY_UPLOADS),
    TOO_MANY_OPEN_UPLOADS(ProtocolErrorCodes.TOO_MANY_OPEN_UPLOADS),
    DEVICE_STAGING_LIMIT(ProtocolErrorCodes.DEVICE_STAGING_LIMIT),
    STAGING_FULL(ProtocolErrorCodes.STAGING_FULL),
    BLOB_UNAVAILABLE(ProtocolErrorCodes.BLOB_UNAVAILABLE),
    STORAGE_BUSY(ProtocolErrorCodes.STORAGE_BUSY),
    BACKUP_BUSY(ProtocolErrorCodes.BACKUP_BUSY),
    FILE_TOO_LARGE(ProtocolErrorCodes.FILE_TOO_LARGE),
    PATCH_TOO_LARGE(ProtocolErrorCodes.PATCH_TOO_LARGE),
    UPLOAD_METADATA_MISSING(ProtocolErrorCodes.UPLOAD_METADATA_MISSING),
    UPLOAD_METADATA_MISMATCH(ProtocolErrorCodes.UPLOAD_METADATA_MISMATCH),
    UPLOAD_LENGTH_MISMATCH(ProtocolErrorCodes.UPLOAD_LENGTH_MISMATCH),

    INVALID_REQUEST,
    UNAUTHORIZED,
    FORBIDDEN,
    NOT_FOUND,
    CONFLICT,
    GONE,
    TOO_LARGE,
    THROTTLED,
    UNAVAILABLE,
    SERVER_ERROR,

    /** An answer that breaks the contract: there is no status. */
    INVALID_ANSWER,
    ;

    companion object {
        private val byCode = entries.filter { it.code != null }.associateBy { it.code }

        fun of(status: Int?, code: String?): ProtocolFailure = byCode[code] ?: when (status) {
            401 -> UNAUTHORIZED
            403 -> FORBIDDEN
            404 -> NOT_FOUND
            409 -> CONFLICT
            410 -> GONE
            413 -> TOO_LARGE
            429 -> THROTTLED
            503 -> UNAVAILABLE
            null -> INVALID_ANSWER
            in 400..499 -> INVALID_REQUEST
            in 500..599 -> SERVER_ERROR
            else -> INVALID_ANSWER
        }
    }
}

val ProtocolException.failure: ProtocolFailure get() = ProtocolFailure.of(status, code)
