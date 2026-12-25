package app.devicecloud.engine.tus

import app.devicecloud.engine.http.AnswerTimeout
import app.devicecloud.engine.http.ChannelClock
import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.http.SystemChannelClock
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.platform.isStopped
import app.devicecloud.engine.platform.onStop
import app.devicecloud.engine.protocol.ProtocolFailure
import app.devicecloud.engine.protocol.brokenContract
import app.devicecloud.engine.protocol.failure
import app.devicecloud.engine.protocol.read
import app.devicecloud.engine.protocol.v1.ManifestEntryErrorCodes
import app.devicecloud.engine.protocol.v1.ProtocolDates
import app.devicecloud.engine.protocol.v1.ProtocolErrorCodes
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.ProtocolHeaders
import app.devicecloud.engine.protocol.v1.TusMetadataKeys
import app.devicecloud.engine.protocol.v1.UploadStatus
import app.devicecloud.engine.run.FileUploader
import app.devicecloud.engine.run.RunStuck
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.util.concurrent.TimeUnit
import kotlin.time.Duration
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds
import okhttp3.Call
import okhttp3.HttpUrl
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okio.BufferedSink
import okio.ByteString.Companion.encodeUtf8

/** Consecutive failures without a new confirmed byte, as in the client of the PC agent (agente-pc.md §4.8). */
private const val MAX_FAILURES = 5

/** Waits for one of the simultaneous or open uploads of the Device to end, which is not a failure of this one. */
private const val MAX_BUSY_WAITS = 10

/** With the waits of [TusUploader], about ten minutes of an upload being finalized. */
private const val MAX_FINALIZING_POLLS = 64

/** A longer `Retry-After` is not waited here: the error goes to the Job. */
private val MAX_WAIT = 5.minutes

/** The answer to the last `PATCH` arrives after the server has checked the whole file. */
private const val LAST_ANSWER_SECONDS = 300

private const val MIN_LIMITED_CHUNK = 256L * 1024
private const val MAX_BLOCK = 64 * 1024

private val OFFSET_TYPE = "application/offset+octet-stream".toMediaType()

/** The states of an upload whose resource counts against the open uploads of the Device. */
private val OPEN_STATES = setOf("receiving", "received", "pending_retry")

private val DENIED = setOf(
    ProtocolErrorCodes.QUOTA_EXCEEDED,
    ManifestEntryErrorCodes.NAME_CONFLICT,
    "node_in_trash",
    "node_action_denied",
)

private enum class Step { CREATE, HEAD, SEND, STATUS }

/**
 * The tus client of the backup (app-android.md §6.5, protocolo-backup.md §4.8). It never sends a `POST` or a `PATCH` again
 * without asking where the upload is, and it sends exactly the size of the entry: a file whose content changed is rejected
 * by the hash of the server.
 */
class TusUploader(
    private val channel: HttpChannel,
    private val limiter: BandwidthLimiter = BandwidthLimiter(),
    private val chunkMaxBytes: Long = CHUNK_MAX_BYTES,
    private val clock: ChannelClock = SystemChannelClock,
) : FileUploader {
    fun upload(request: UploadRequest, source: UploadSource, stop: StopSignal = StopController()): UploadOutcome =
        upload(request, source, stop) {}

    /** Blocks until the upload is over. [onLocation] gets the resource as soon as it is known, to resume it later. */
    override fun upload(
        request: UploadRequest,
        source: UploadSource,
        stop: StopSignal,
        onLocation: (String) -> Unit,
    ): UploadOutcome = try {
        Transfer(request, source, stop, onLocation).run()
    } catch (e: IOException) {
        if (e is UploadSourceException || !stop.isStopped) throw e
        UploadOutcome.Stopped
    }

    /**
     * `DELETE` of the resource of the upload. The one of an adopted upload is not known: the server says it in the answer to
     * the `POST`, which it refuses before looking at the metadata while the resource is open.
     */
    override fun abandon(request: UploadRequest, stop: StopSignal) {
        Transfer(request, { throw IOException("An abandoned upload is not read.") }, stop) {}.abandon()
    }

    private inner class Transfer(
        private val entry: UploadRequest,
        private val source: UploadSource,
        private val stop: StopSignal,
        private val onLocation: (String) -> Unit,
    ) {
        private var location = entry.location
        private var step = if (entry.location == null) Step.CREATE else Step.HEAD
        private var offset = 0L
        private var reached = 0L
        private var failures = 0
        private var unauthorized = 0
        private var busyWaits = 0
        private var polls = 0

        fun abandon() {
            if (location == null) locate()
            val resource = location ?: return
            execute(tus(channel.url(resource)).delete().build()) { }
        }

        private fun locate() {
            if (status().state !in OPEN_STATES) return
            try {
                create()
            } catch (e: ProtocolException) {
                val open = e.location
                if (e.code != ProtocolErrorCodes.UPLOAD_IN_PROGRESS || open == null) throw e
                follow(open, channel.url("uploads"))
            }
        }

        fun run(): UploadOutcome {
            while (!stop.isStopped) {
                try {
                    val outcome = when (step) {
                        // A file that cannot be opened leaves no resource behind: a Device has few open uploads.
                        Step.CREATE -> open(0).close().let { create() }
                        Step.HEAD -> head()
                        Step.SEND -> send()
                        Step.STATUS -> settle(status(), finalized = false)
                    }
                    if (outcome != null) return outcome
                } catch (e: UploadSourceException) {
                    throw e
                } catch (e: ProtocolException) {
                    if (stop.isStopped) throw e
                    refused(e)?.let { return it }
                } catch (e: IOException) {
                    if (stop.isStopped) throw e
                    // The answer to the last chunk may be the one that was lost: the content may already be there.
                    val asks = step == Step.STATUS || (step == Step.SEND && isLastChunk())
                    failed(e, if (asks) Step.STATUS else resume())
                }
            }
            return UploadOutcome.Stopped
        }

        private fun create(): UploadOutcome? {
            val request = tus(channel.url("uploads"))
                .header("Upload-Length", entry.size.toString())
                .header("Upload-Metadata", metadata())
                .post(ByteArray(0).toRequestBody())
                .build()
            return execute(request) { response ->
                val created = response.header("Location") ?: throw brokenContract("A created upload has no Location.")
                follow(created, response.request.url)
                offset = 0
                confirmation(response) ?: run {
                    step = if (entry.size == 0L) Step.STATUS else Step.SEND
                    null
                }
            }
        }

        private fun head(): UploadOutcome? {
            val request = tus(channel.url(location!!)).head().build()
            val stored = execute(request) { it.header("Upload-Offset")?.toLongOrNull() }
            if (stored == null || stored !in 0..entry.size) throw brokenContract("The upload has no valid Upload-Offset.")
            confirm(stored)
            offset = stored
            step = if (stored == entry.size) Step.STATUS else Step.SEND
            return null
        }

        private fun send(): UploadOutcome? {
            val length = chunkLength()
            val last = offset + length == entry.size
            val stream = open(offset)
            stream.use {
                val body = ChunkBody(stream, length, stop)
                val request = tus(channel.url(location!!))
                    .header("Upload-Offset", offset.toString())
                    .patch(body)
                    .apply { if (last) tag(AnswerTimeout::class.java, AnswerTimeout(LAST_ANSWER_SECONDS)) }
                    .build()
                return try {
                    execute(request) { response -> sent(response, length, last) }
                } catch (e: IOException) {
                    throw body.failure ?: e
                }
            }
        }

        private fun sent(response: Response, length: Long, last: Boolean): UploadOutcome? {
            if (response.code == 202) {
                step = Step.STATUS
                return null
            }
            if (last) confirmation(response)?.let { return it }
            val stored = response.header("Upload-Offset")?.toLongOrNull()
            if (stored == null || stored <= offset || stored > offset + length) {
                failed(brokenContract("The server did not say how far the upload got."), Step.HEAD)
                return null
            }
            confirm(stored)
            offset = stored
            if (stored == entry.size) step = Step.STATUS
            return null
        }

        private fun settle(status: UploadStatus, finalized: Boolean): UploadOutcome? {
            when (status.state) {
                "committed" -> return committed(status)
                "hash_mismatch" -> return UploadOutcome.HashMismatch
                "cancelled" -> return UploadOutcome.Gone
                "received", "pending_retry", "failed" ->
                    if (finalized) {
                        failed(RunStuck("The upload could not be finalized (${status.state})."), Step.STATUS)
                    } else {
                        post(channel.url("api/uploads/${entry.uploadId}/finalize"))
                        return settle(status(), finalized = true)
                    }
                "waiting", "ready" -> failed(RunStuck("The server has no content for the upload."), Step.CREATE, immediate = true)
                "receiving" -> failed(RunStuck("The upload is not complete."), resume(), immediate = true)
                "finalizing" -> {
                    if (++polls > MAX_FINALIZING_POLLS) throw RunStuck("The server is still finalizing the upload.")
                    pause(minOf(10, 1 shl minOf(polls, 4)).seconds)
                    step = Step.STATUS
                }
                else -> throw brokenContract("Unknown state of an upload: ${status.state}.")
            }
            return null
        }

        /** What to do about an error answer; returns when the upload is over. */
        private fun refused(error: ProtocolException): UploadOutcome? {
            val status = error.status ?: throw error
            val code = error.code
            val alreadyCreated = error.location
            when {
                status == 460 || code == ProtocolErrorCodes.HASH_MISMATCH -> return UploadOutcome.HashMismatch
                code in DENIED -> return UploadOutcome.Denied(error)
                status == 410 && step != Step.STATUS -> return gone()
                code == ProtocolErrorCodes.TOO_MANY_UPLOADS || code == ProtocolErrorCodes.TOO_MANY_OPEN_UPLOADS -> {
                    if (++busyWaits > MAX_BUSY_WAITS) throw error
                    pause(waitFor(error) ?: 1.seconds)
                }
                // The channel has already renewed the token, if it could: the chunk was not sent again.
                status == 401 && (step == Step.SEND || step == Step.CREATE) -> {
                    if (++unauthorized >= MAX_FAILURES) throw error
                    step = resume()
                }
                status == 409 && step == Step.CREATE && code == ProtocolErrorCodes.UPLOAD_IN_PROGRESS && alreadyCreated != null -> {
                    follow(alreadyCreated, channel.url("uploads"))
                    failed(error, Step.HEAD, immediate = true)
                }
                status == 404 && step == Step.HEAD -> failed(error, Step.CREATE, immediate = true)
                status == 404 && step == Step.SEND -> failed(error, Step.HEAD, immediate = true)
                status == 409 && step == Step.HEAD -> failed(error, Step.STATUS, immediate = true)
                status == 409 && step == Step.SEND ->
                    failed(error, if (code == null) Step.HEAD else Step.STATUS, immediate = true)
                error.failure == ProtocolFailure.UPLOAD_NOT_RECEIVED && step == Step.STATUS -> failed(error, resume(), immediate = true)
                status < 500 && !error.retryable -> throw error
                else -> {
                    val received = step == Step.SEND &&
                        (isLastChunk() || code == ProtocolErrorCodes.BLOB_UNAVAILABLE || code == ProtocolErrorCodes.STORAGE_BUSY)
                    val next = if (received || step == Step.STATUS) Step.STATUS else resume()
                    failed(error, next, wait = waitFor(error))
                }
            }
            return null
        }

        private fun gone(): UploadOutcome {
            val status = try {
                status()
            } catch (e: ProtocolException) {
                if (e.status == 404) return UploadOutcome.Gone
                throw e
            }
            return when (status.state) {
                "committed" -> committed(status)
                "hash_mismatch" -> UploadOutcome.HashMismatch
                else -> UploadOutcome.Gone
            }
        }

        private fun failed(error: IOException, next: Step, immediate: Boolean = false, wait: Duration? = null) {
            if (++failures >= MAX_FAILURES) throw error
            step = next
            val backoff = if (immediate && failures == 1) Duration.ZERO else (1 shl (failures - 1)).seconds
            pause(wait ?: backoff)
        }

        private fun waitFor(error: ProtocolException): Duration? =
            error.retryAfter?.also { if (it > MAX_WAIT) throw error }

        private fun pause(duration: Duration) {
            if (duration > Duration.ZERO) clock.sleep(duration) { stop.isStopped }
        }

        private fun confirm(stored: Long) {
            if (stored <= reached) return
            reached = stored
            failures = 0
            unauthorized = 0
            busyWaits = 0
        }

        private fun resume() = if (location == null) Step.CREATE else Step.HEAD

        private fun chunkLength(): Long {
            val limited = limiter.bytesPerSecond?.let { minOf(chunkMaxBytes, maxOf(MIN_LIMITED_CHUNK, it * 60)) }
            return minOf(limited ?: chunkMaxBytes, entry.maxPatchBytes, entry.size - offset)
        }

        private fun isLastChunk() = offset + chunkLength() == entry.size

        private fun open(offset: Long): InputStream = try {
            source.open(offset)
        } catch (e: Exception) {
            throw UploadSourceException("The file cannot be opened.", e, shrunk = e is EOFException)
        }

        private fun tus(url: HttpUrl) = Request.Builder().url(url).header("Tus-Resumable", "1.0.0")

        private fun metadata(): String = listOf(
            TusMetadataKeys.UPLOAD_ID to entry.uploadId,
            TusMetadataKeys.RUN_ID to entry.runId,
            TusMetadataKeys.NODE_PATH to entry.nodePath,
            TusMetadataKeys.SHA256 to entry.sha256.toString(),
            TusMetadataKeys.SIZE to entry.size.toString(),
            TusMetadataKeys.MTIME to ProtocolDates.format(entry.mtime),
        ).joinToString(",") { (key, value) -> "$key ${value.encodeUtf8().base64()}" }

        /** Keeps the resource as a route of the channel; only a `uploads/<id>` of the server that was asked is followed. */
        private fun follow(answered: String, asked: HttpUrl) {
            val url = asked.resolve(answered)
            val collection = channel.url("uploads").pathSegments
            val id = url?.pathSegments?.lastOrNull().orEmpty()
            if (url == null || url.scheme != asked.scheme || url.host != asked.host || url.port != asked.port ||
                url.pathSegments != collection + id || id.isEmpty()
            ) {
                throw brokenContract("The resource of the upload is not on the server: $answered")
            }
            val route = "uploads/${url.encodedPathSegments.last()}"
            location = route
            onLocation(route)
        }

        private fun confirmation(response: Response): UploadOutcome? =
            response.header(ProtocolHeaders.UPLOAD_RESULT)?.let { UploadOutcome.Confirmed(result(it)) }

        private fun committed(status: UploadStatus): UploadOutcome =
            UploadOutcome.Confirmed(result(status.result), status.versionId)

        private fun result(value: String?): UploadResult =
            UploadResult.entries.firstOrNull { it.name.lowercase() == value }
                ?: throw brokenContract("Unknown result of an upload: $value.")

        private fun status(): UploadStatus {
            val request = Request.Builder().url(channel.url("api/uploads/${entry.uploadId}")).build()
            return execute(request) { it.read(UploadStatus::fromJson) }
        }

        private fun post(url: HttpUrl) =
            execute(Request.Builder().url(url).post(ByteArray(0).toRequestBody()).build()) { }

        /** Every request of the upload is cancelled as soon as the stop is raised. */
        private fun <T> execute(request: Request, read: (Response) -> T): T {
            val call: Call = channel.client.newCall(request)
            return stop.onStop { call.cancel() }.use { call.execute().use(read) }
        }
    }

    /** One chunk, read from the file while it is sent, at the pace of the limit. */
    private inner class ChunkBody(private val stream: InputStream, private val length: Long, private val stop: StopSignal) :
        RequestBody() {
        /** Set when the file, not the network, broke the request. */
        var failure: UploadSourceException? = null
            private set

        override fun contentType() = OFFSET_TYPE

        override fun contentLength() = length

        override fun isOneShot() = true

        override fun writeTo(sink: BufferedSink) {
            val block = limiter.bytesPerSecond?.coerceIn(1, MAX_BLOCK.toLong())?.toInt() ?: MAX_BLOCK
            val buffer = ByteArray(block)
            var left = length
            while (left > 0) {
                val read = try {
                    stream.read(buffer, 0, minOf(left, block.toLong()).toInt())
                } catch (e: Exception) {
                    throw UploadSourceException("The file cannot be read.", e).also { failure = it }
                }
                if (read < 0) {
                    throw UploadSourceException("The file is shorter than its size in the plan.", shrunk = true).also { failure = it }
                }
                limiter.acquire(read) { stop.isStopped }
                sink.write(buffer, 0, read)
                left -= read
            }
        }
    }

    companion object {
        const val CHUNK_MAX_BYTES = 8L * 1024 * 1024
    }
}
