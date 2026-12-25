package app.devicecloud.engine.run

import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.IndexEntry
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.LocalRunEntry
import app.devicecloud.engine.platform.LocalRunIssue
import app.devicecloud.engine.platform.PlanItemKind
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.platform.isStopped
import app.devicecloud.engine.protocol.BackupProtocolClient
import app.devicecloud.engine.protocol.ProtocolFailure
import app.devicecloud.engine.protocol.failure
import app.devicecloud.engine.protocol.interruptibleBy
import app.devicecloud.engine.protocol.interrupting
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.ClientIssueCodes
import app.devicecloud.engine.protocol.v1.ContentHash
import app.devicecloud.engine.protocol.v1.FileEntryResults
import app.devicecloud.engine.protocol.v1.PendingUpload
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.protocol.v1.ReplanRequest
import app.devicecloud.engine.protocol.v1.RunState
import app.devicecloud.engine.protocol.v1.UploadResults
import app.devicecloud.engine.scan.ScanSettings
import app.devicecloud.engine.tus.UploadOutcome
import app.devicecloud.engine.tus.UploadRequest
import app.devicecloud.engine.tus.UploadResult
import app.devicecloud.engine.tus.UploadSourceException
import app.devicecloud.engine.tus.uploadSource
import java.io.IOException
import java.security.MessageDigest
import java.time.Instant
import java.time.temporal.ChronoUnit
import kotlin.time.Duration
import kotlin.time.Duration.Companion.minutes
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/**
 * The uploads of one run, in one call: each pending entry is tried once, those that failed less first
 * (app-android.md §6). It throws what ends the whole pass: the run is over, there is no session or no server.
 */
internal class UploadPass(
    private val protocol: BackupProtocolClient,
    private val gate: RunGate,
    private val clock: EngineClock,
    private val readers: (AgentJobSource) -> SourceReader,
    private val files: FileUploader,
    private val settings: ScanSettings,
    private val pause: suspend (Duration) -> Unit,
    private val run: LocalRun,
    private val job: AgentJob,
    private val limits: ProtocolLimits,
    private val permit: RunPermit,
    private val halt: StopSignal,
) {
    private val turn = Mutex()
    private val page = ArrayDeque<LocalRunEntry>()
    private var round = 0
    private var after: Long? = null
    private val tried = HashSet<Long>()
    private val sources = HashMap<String, Boolean>()
    private var rejectionsInARow = 0
    @Volatile
    private var cut = false
    private var error: IOException? = null
    private var retryAfter: Duration? = null

    /** What is left to try: the reason of the last failure when there is one. */
    class Left(val error: IOException?, val retryAfter: Duration?)

    /** Null when nothing is left that this Device can upload. */
    suspend fun upload(): Left? {
        adopt()
        coroutineScope {
            repeat(limits.maxConcurrentUploads.coerceIn(1, RunExecutor.MAX_PARALLEL_UPLOADS)) {
                launch {
                    while (true) {
                        val entry = next() ?: break
                        one(entry)
                    }
                }
            }
        }
        return if (leftOver()) Left(error, retryAfter) else null
    }

    /** The uploads the server holds as pending: it may have some that were never saved here. */
    suspend fun adopt() {
        val known = HashMap<String, Long>()
        var last = -1L
        var unanswered = false
        val marked = gate.transaction(permit) {
            eachEntry { entry ->
                entry.entryId?.let { known[it] = entry.seq }
                last = entry.seq
                if (entry.result == FileEntryResults.UPLOAD && entry.uploadId == null) unanswered = true
            }
            PendingAdoption.marked(stored())
        }
        // Otherwise the device knows every upload of the run: listing them costs a request per page in every slice.
        if (!marked && !unanswered) return
        val pending = call { listPendingUploads(run.serverRunId!!) }.iterator()
        while (true) {
            val chunk = call {
                ArrayList<PendingUpload>().apply { while (size < settings.batchSize && pending.hasNext()) add(pending.next()) }
            }
            if (chunk.isEmpty()) break
            gate.transaction(permit) {
                chunk.forEach { upload ->
                    val seq = known[upload.entryId]
                    if (seq == null) {
                        putRunEntry(upload.entry(++last))
                        known[upload.entryId] = last
                        return@forEach
                    }
                    val entry = runEntries(run.id, seq - 1, 1).firstOrNull() ?: return@forEach
                    if (entry.result == FileEntryResults.UPLOAD && entry.uploadId != upload.uploadId) {
                        // Replanned, and the answer was lost: the date of the new content is not known.
                        putRunEntry(
                            entry.copy(
                                size = upload.size,
                                sha256 = upload.sha256.hex,
                                uploadId = upload.uploadId,
                                tusLocation = null,
                                mtimeUtc = null,
                                sourceMtimeUtc = null,
                            ),
                        )
                    }
                }
            }
        }
        if (marked) gate.transaction(permit) { stored()?.let { putRun(PendingAdoption.clear(it)) } }
    }

    private fun StateTransaction.stored(): LocalRun? = unfinishedRuns().firstOrNull { it.id == run.id }

    private fun PendingUpload.entry(seq: Long) = LocalRunEntry(
        localRunId = run.id,
        seq = seq,
        sourceName = source,
        relativePath = path,
        kind = PlanItemKind.File,
        size = size,
        mtimeUtc = null,
        sha256 = sha256.hex,
        entryId = entryId,
        result = FileEntryResults.UPLOAD,
        uploadId = uploadId,
        tusLocation = null,
        attempts = 0,
        sourceMtimeUtc = null,
        changeSeenAtUtc = null,
    )

    private suspend fun next(): LocalRunEntry? = turn.withLock {
        while (true) {
            if (cut || halt.isStopped) return@withLock null
            page.removeFirstOrNull()?.let { return@withLock it }
            if (round >= MAX_ATTEMPTS) return@withLock null
            val read = gate.transaction(permit) { runEntries(run.id, after, settings.batchSize) }
            read.filterTo(page) { it.result == FileEntryResults.UPLOAD && it.attempts == round && it.seq !in tried }
            after = read.lastOrNull()?.seq
            if (read.size < settings.batchSize) {
                round++
                after = null
            }
        }
        @Suppress("UNREACHABLE_CODE")
        null
    }

    private suspend fun leftOver(): Boolean = gate.transaction(permit) {
        var left = false
        eachEntry { if (it.result == FileEntryResults.UPLOAD && sources[it.sourceName] != false) left = true }
        left
    }

    private fun StateTransaction.eachEntry(block: (LocalRunEntry) -> Unit) {
        var after: Long? = null
        do {
            val read = runEntries(run.id, after, settings.batchSize)
            read.forEach(block)
            after = read.lastOrNull()?.seq
        } while (read.size >= settings.batchSize)
    }

    private suspend fun one(queued: LocalRunEntry) {
        val source = job.sources.firstOrNull { it.name == queued.sourceName }
        if (source == null) {
            clientError(queued, ClientIssueCodes.SOURCE_NOT_FOUND)
            return
        }
        val reader = readers(source)
        if (!readable(source, reader)) return
        // What the catches work with: the upload may have got a resource, a date or a new id since the entry was read.
        var latest = queued
        try {
            send(queued, source, reader) { latest = it }
        } catch (e: UploadSourceException) {
            unreadable(source, reader, latest, e.shrunk)
        } catch (_: SecurityException) {
            unreadable(source, reader, latest)
        } catch (e: ProtocolException) {
            refused(latest, e)
        } catch (e: IOException) {
            // Without a network nothing else would get through either; no attempt is counted.
            error = e
            cut = true
        }
    }

    /**
     * The source is asked again: if it has gone away (an SD card taken out), the failure is not the file's and the entry
     * waits as it is, with the resource it may have.
     */
    private suspend fun unreadable(
        source: AgentJobSource,
        reader: SourceReader,
        entry: LocalRunEntry,
        shrunk: Boolean = false,
    ) {
        if (!readable(source, reader, again = true)) return
        if (shrunk) changing(entry) else clientError(entry, ClientIssueCodes.UNREADABLE)
    }

    private suspend fun changing(entry: LocalRunEntry) {
        clientIssue(entry, ClientIssueCodes.FILE_CHANGING)
        save(entry.copy(result = SKIPPED))
        abandon(entry)
    }

    /**
     * A source that cannot be listed whole is not uploaded either: what the reader answers cannot be trusted. A source
     * found lost stays so for the rest of the pass.
     */
    private suspend fun readable(source: AgentJobSource, reader: SourceReader, again: Boolean = false): Boolean = turn.withLock {
        sources[source.name]?.takeIf { !it || !again } ?: run {
            val code = try {
                when (withContext(Dispatchers.IO) { reader.probe(SourceRef(source.clientPath), null) }) {
                    SourceProbe.AccessLost -> ClientIssueCodes.CLIENT_SOURCE_ACCESS_LOST
                    SourceProbe.NotFound -> ClientIssueCodes.SOURCE_NOT_FOUND
                    else -> null
                }
            } catch (_: IOException) {
                ClientIssueCodes.UNREADABLE
            }
            if (code != null) gate.transaction(permit) { issue(source.name, null, code) }
            (code == null).also { sources[source.name] = it }
        }
    }

    private suspend fun send(
        queued: LocalRunEntry,
        source: AgentJobSource,
        reader: SourceReader,
        changed: (LocalRunEntry) -> Unit,
    ) {
        var entry = queued
        var replans = 0
        while (true) {
            if (halt.isStopped) return
            val uploadId = entry.uploadId
            if (uploadId == null) {
                // A replan that was never answered, and the server lists no upload for the entry: it is asked again.
                if (entry.entryId == null || replans++ >= MAX_REPLANS) return save(entry.copy(result = UPLOAD_FAILED))
                entry = replan(entry, source, reader, changed) ?: return
                changed(entry)
                continue
            }
            if (entry.mtimeUtc == null) entry = dated(entry, source, reader) ?: return
            changed(entry)
            var current = entry
            val request = request(entry, uploadId, "${source.name}/${entry.relativePath}")
            val content = reader.uploadSource(SourceRef(source.clientPath), entry.relativePath)
            val outcome = withContext(Dispatchers.IO) {
                files.upload(request, content, halt) { location ->
                    current = current.copy(tusLocation = location)
                    changed(current)
                    runBlocking { save(current) }
                }
            }
            entry = current
            when (outcome) {
                is UploadOutcome.Confirmed -> return confirmed(entry, outcome.result.wire())
                UploadOutcome.HashMismatch -> {
                    if (replans++ >= MAX_REPLANS) return save(entry.copy(result = SKIPPED))
                    entry = replan(entry, source, reader, changed) ?: return
                    changed(entry)
                }
                UploadOutcome.Gone -> return gone(entry)
                is UploadOutcome.Denied -> return denied(entry, outcome.error)
                UploadOutcome.Stopped -> return
            }
        }
    }

    /**
     * An adopted upload has no date: the one the file has now travels. The server may already hold the content that was
     * planned, so the file is read again, and if it is another one the entry is marked: what is confirmed then does not
     * serve as a prefilter. Null when there is nothing to upload.
     */
    private suspend fun dated(entry: LocalRunEntry, source: AgentJobSource, reader: SourceReader): LocalRunEntry? {
        val content = read(entry, source, reader) ?: return null
        val planned = content.size == entry.size && content.sha256 == entry.sha256?.removePrefix(ContentHash.PREFIX)
        return entry.copy(
            mtimeUtc = content.mtime ?: Instant.EPOCH,
            sourceMtimeUtc = if (planned) content.mtime else OTHER_CONTENT,
        )
    }

    /** Null, with the entry closed, when the file cannot be taken as it is. */
    private suspend fun read(entry: LocalRunEntry, source: AgentJobSource, reader: SourceReader): Content? {
        val content = try {
            hash(source, reader, entry.relativePath)
        } catch (_: TooLarge) {
            clientError(entry, ClientIssueCodes.TOO_LARGE)
            return null
        }
        if (content == null) changing(entry)
        return content
    }

    private class Content(val size: Long, val mtime: Instant?, val sha256: String)

    private class TooLarge : Exception()

    /** The file as it is now, or null when it changed during every read. */
    private suspend fun hash(source: AgentJobSource, reader: SourceReader, path: String): Content? =
        withContext(Dispatchers.IO) {
            val reference = SourceRef(source.clientPath)
            val digest = MessageDigest.getInstance("SHA-256")
            val buffer = ByteArray(settings.bufferBytes)
            try {
                repeat(settings.hashAttempts) {
                    digest.reset()
                    var bytes = 0L
                    val before = reader.openRead(reference, path)
                    before.use { handle ->
                        while (true) {
                            ensureActive()
                            val read = handle.stream.read(buffer)
                            if (read < 0) break
                            digest.update(buffer, 0, read)
                            bytes += read
                            if (bytes > limits.maxFileBytes) throw TooLarge()
                        }
                    }
                    val after = reader.openRead(reference, path).also { it.close() }
                    if (bytes == after.size && after.size == before.size && after.mtimeUtc == before.mtimeUtc) {
                        val sha256 = digest.digest().joinToString("") { byte -> "%02x".format(byte) }
                        return@withContext Content(bytes, after.mtimeUtc, sha256)
                    }
                }
                null
            } catch (e: IOException) {
                throw UploadSourceException("The file cannot be read.", e)
            }
        }

    /** Null when there is nothing more to upload for the entry. */
    private suspend fun replan(
        entry: LocalRunEntry,
        source: AgentJobSource,
        reader: SourceReader,
        changed: (LocalRunEntry) -> Unit,
    ): LocalRunEntry? {
        val entryId = entry.entryId ?: return attempted(entry).let { null }
        val content = read(entry, source, reader) ?: return null
        // Same rule as the scan: a content that changed under the same date travels with the moment it was seen.
        val changed = content.sha256 != entry.sha256?.removePrefix(ContentHash.PREFIX)
        val provider = content.mtime
        // For a marked adopted upload, the date the server accepted is the one that travelled.
        val known = if (entry.sourceMtimeUtc == OTHER_CONTENT) entry.mtimeUtc else entry.sourceMtimeUtc
        val unmoved = provider == null || provider.millis() == known?.millis()
        val seen = when {
            changed -> clock.wallNow().takeIf { unmoved }
            else -> entry.changeSeenAtUtc?.takeIf { unmoved }
        }
        val mtime = seen ?: provider ?: entry.mtimeUtc!!
        val request = ReplanRequest(entryId, content.size, mtime, ContentHash.parse(ContentHash.PREFIX + content.sha256))
        // Stored before asking: without an answer the upload of the entry is unknown, and only the server can tell.
        val asked = entry.copy(uploadId = null, tusLocation = null)
        changed(asked)
        save(asked)
        val answer = try {
            call { replan(run.serverRunId!!, request) }
        } catch (e: ProtocolException) {
            // A refusal says that nothing changed; a server error says nothing.
            if (e.status.let { it != null && it < 500 }) {
                changed(entry)
                save(entry)
            }
            if (e.failure != ProtocolFailure.ENTRY_NOT_REPLANNABLE) throw e
            attempted(entry)
            return null
        }
        val replanned = entry.copy(
            size = content.size,
            mtimeUtc = mtime,
            sha256 = content.sha256,
            sourceMtimeUtc = provider,
            changeSeenAtUtc = seen,
            uploadId = answer.uploadId,
            tusLocation = null,
        )
        return when (answer.result) {
            FileEntryResults.UPLOAD -> replanned.also { save(it) }
            // The server has committed a version with this content.
            FileEntryResults.UNCHANGED, FileEntryResults.LINK -> confirmed(replanned, answer.result).let { null }
            SKIPPED -> save(replanned.copy(result = SKIPPED)).let { null }
            else -> attempted(entry).let { null }
        }
    }

    private suspend fun confirmed(entry: LocalRunEntry, result: String) {
        turn.withLock { rejectionsInARow = 0 }
        gate.transaction(permit) {
            putRunEntry(entry.copy(result = result))
            val other = entry.sourceMtimeUtc == OTHER_CONTENT
            putIndexEntry(
                IndexEntry(
                    jobId = run.jobId,
                    sourceName = entry.sourceName,
                    relativePath = entry.relativePath,
                    size = entry.size!!,
                    mtimeUtc = entry.sourceMtimeUtc ?: entry.mtimeUtc!!,
                    sha256 = entry.sha256,
                    state = if (other) IndexState.Pending else IndexState.Confirmed,
                    lastResult = result,
                    lastSeenScanId = run.scanId,
                    confirmedAt = clock.wallNow().takeUnless { other },
                    changeSeenAtUtc = entry.changeSeenAtUtc,
                ),
            )
        }
    }

    private suspend fun denied(entry: LocalRunEntry, error: ProtocolException) {
        // A quota that fails one upload leaves the Run alive; one that has ended it stops the pass.
        if (error.failure == ProtocolFailure.QUOTA_EXCEEDED && !running()) throw error
        gate.transaction(permit) {
            putRunEntry(entry.copy(result = DENIED))
            val known = indexEntry(run.jobId, entry.sourceName, entry.relativePath)
            if (known?.state == IndexState.Confirmed) {
                putIndexEntry(known.copy(state = IndexState.Pending, lastResult = DENIED, confirmedAt = null))
            }
        }
    }

    private suspend fun <T> call(block: BackupProtocolClient.() -> T): T =
        withContext(Dispatchers.IO) { interruptibleBy(halt) { protocol.block() } }

    private suspend fun running(): Boolean {
        val state = call { getRun(run.serverRunId!!) }.state
        return state == RunState.UPLOADING || state == RunState.PLANNING
    }

    private suspend fun gone(entry: LocalRunEntry) {
        if (!running()) throw ProtocolException(409, ProtocolFailure.RUN_NOT_ACTIVE.code)
        attempted(entry)
        turn.withLock { error = RunStuck("The server gave up an upload.") }
    }

    private suspend fun refused(entry: LocalRunEntry, e: ProtocolException) {
        if (e.failure == ProtocolFailure.QUOTA_EXCEEDED) return denied(entry, e)
        // Neither of these says anything of the file: the session, and an app the server no longer takes.
        if (e.failure in RunExecutor.OVER || e.status == 401 || e.status == 426) throw e
        val status = e.status
        if (!e.retryable && status != null && status != 429 && status < 500) {
            save(entry.copy(result = UPLOAD_FAILED))
            abandon(entry)
            return
        }
        attempted(entry)
        val wait = e.retryAfter
        turn.withLock {
            error = e
            if (wait != null) retryAfter = wait
            if (++rejectionsInARow >= MAX_REJECTIONS || (wait != null && wait > LONGEST_WAIT)) cut = true
        }
        if (wait != null && wait <= LONGEST_WAIT) halt.interrupting { pause(wait) }
    }

    /** One of the three attempts an entry has. */
    private suspend fun attempted(entry: LocalRunEntry) {
        turn.withLock { tried += entry.seq }
        val attempts = entry.attempts + 1
        save(entry.copy(attempts = attempts, result = if (attempts >= MAX_ATTEMPTS) UPLOAD_FAILED else entry.result))
        if (attempts >= MAX_ATTEMPTS) abandon(entry)
    }

    /**
     * Frees the open upload of an entry that will not be sent. Only an entry with a resource, or an adopted one (it has no
     * date yet and the server may hold its resource), is worth the requests. A failure changes nothing: the server drops
     * the resource when it expires.
     */
    private suspend fun abandon(entry: LocalRunEntry) {
        if (entry.tusLocation == null && entry.mtimeUtc != null) return
        val uploadId = entry.uploadId ?: return
        val request = request(entry, uploadId, "${entry.sourceName}/${entry.relativePath}")
        try {
            withContext(Dispatchers.IO) { files.abandon(request, halt) }
        } catch (_: IOException) {
        }
    }

    private fun request(entry: LocalRunEntry, uploadId: String, nodePath: String) = UploadRequest(
        uploadId = uploadId,
        runId = run.serverRunId!!,
        nodePath = nodePath,
        sha256 = ContentHash.parse(ContentHash.PREFIX + entry.sha256!!.removePrefix(ContentHash.PREFIX)),
        size = entry.size!!,
        mtime = entry.mtimeUtc ?: Instant.EPOCH,
        maxPatchBytes = limits.maxPatchBytes,
        location = entry.tusLocation,
    )

    private suspend fun save(entry: LocalRunEntry) {
        gate.transaction(permit) { putRunEntry(entry) }
    }

    private suspend fun clientError(entry: LocalRunEntry, code: String) {
        gate.transaction(permit) {
            putRunEntry(entry.copy(result = CLIENT_ERROR))
            issue(entry.sourceName, entry.relativePath, code)
        }
        abandon(entry)
    }

    private suspend fun clientIssue(entry: LocalRunEntry, code: String) {
        gate.transaction(permit) { issue(entry.sourceName, entry.relativePath, code) }
    }

    /** What the run already says, read once: only this pass adds to it while it lasts. */
    private var noted: HashSet<Triple<String, String?, String>>? = null
    private var nextIssue = 0L

    private fun StateTransaction.issue(source: String, path: String?, code: String) {
        val known = noted ?: runIssues(run.id).let { issues ->
            nextIssue = (issues.maxOfOrNull { it.seq } ?: -1) + 1
            issues.mapTo(HashSet()) { Triple(it.sourceName, it.relativePath, it.code) }
        }.also { noted = it }
        if (!known.add(Triple(source, path, code))) return
        putRunIssue(LocalRunIssue(run.id, nextIssue++, source, path, code))
    }

    private fun Instant.millis(): Instant = truncatedTo(ChronoUnit.MILLIS)

    private fun UploadResult.wire() = when (this) {
        UploadResult.CREATED -> UploadResults.CREATED
        UploadResult.UNCHANGED -> UploadResults.UNCHANGED
        UploadResult.SUPERSEDED -> UploadResults.SUPERSEDED
    }

    private companion object {
        const val MAX_ATTEMPTS = 3
        const val MAX_REPLANS = 5
        const val MAX_REJECTIONS = 3
        val LONGEST_WAIT = 5.minutes
        const val UPLOAD_FAILED = "upload_failed"
        const val SKIPPED = "skipped"
        const val DENIED = "denied"
        const val CLIENT_ERROR = "client_error"

        /** `sourceMtimeUtc` of an adopted upload whose file no longer has the planned content. */
        val OTHER_CONTENT: Instant = Instant.EPOCH
    }
}
