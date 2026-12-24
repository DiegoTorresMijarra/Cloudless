package app.devicecloud.engine.tus

import app.devicecloud.engine.protocol.v1.ContentHash
import app.devicecloud.engine.protocol.v1.ProtocolException
import java.io.IOException
import java.io.InputStream
import java.time.Instant

/** An `upload` entry of the plan. [location] is the resource a previous attempt created, as told to `onLocation`. */
data class UploadRequest(
    val uploadId: String,
    val runId: String,
    /** `<source>/<path>`. */
    val nodePath: String,
    val sha256: ContentHash,
    val size: Long,
    val mtime: Instant,
    val maxPatchBytes: Long,
    val location: String? = null,
)

/** The content of the file from [offset] on; the caller of the stream closes it. */
fun interface UploadSource {
    fun open(offset: Long): InputStream
}

/** The file cannot be read any more, or it is shorter than the entry says: nothing is retried. */
class UploadSourceException(message: String, cause: Throwable? = null) : IOException(message, cause)

enum class UploadResult { CREATED, UNCHANGED, SUPERSEDED }

sealed interface UploadOutcome {
    /** The server holds the content. [versionId] is only known when the status of the upload was asked. */
    data class Confirmed(val result: UploadResult, val versionId: String? = null) : UploadOutcome

    /** `460`: the content is not the one that was hashed; the entry needs a replan. */
    data object HashMismatch : UploadOutcome

    /** The server closed the upload without keeping the content. */
    data object Gone : UploadOutcome

    /** The server will never accept this file: `quota_exceeded`, `name_conflict`, `node_in_trash`, `node_action_denied`. */
    data class Denied(val error: ProtocolException) : UploadOutcome

    /** The [StopSignal] was raised. The next attempt asks the server how far it got. */
    data object Stopped : UploadOutcome
}
