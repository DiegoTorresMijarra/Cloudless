package app.devicecloud.engine.scan

import app.devicecloud.engine.gate.LeaseLost
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EntryType
import app.devicecloud.engine.platform.IndexEntry
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.SourceState
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.platform.isStopped
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.ClientIssueCodes
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import java.io.IOException
import java.security.MessageDigest
import java.text.Normalizer
import java.time.Instant
import java.time.temporal.ChronoUnit
import kotlin.coroutines.coroutineContext
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.catch
import kotlinx.coroutines.withContext

/**
 * One source of a Job to be scanned.
 *
 * [scanId] identifies this scan and is new every time, also when a `LocalRun` is resumed: with a repeated one,
 * what an earlier attempt saw would count as seen.
 */
data class ScanRequest(
    val job: AgentJob,
    val source: AgentJobSource,
    val reader: SourceReader,
    val scanId: String,
    val limits: ProtocolLimits,
    val cache: HashCache? = null,
)

/** What an earlier slice of the same run read: the scan is repeated, the reading is not. */
interface HashCache {
    /** Says which root this scan found, before anything is asked. */
    suspend fun root(identity: RootIdentity)

    /** The hash of the file if it was read with this size and date. */
    fun sha256(relativePath: String, size: Long, mtimeUtc: Instant): String?
}

/**
 * A file for the plan.
 *
 * @property size bytes read while hashing.
 * @property mtimeUtc the date to send: the one of the provider or, when that one cannot be trusted, the
 *   date the engine saw the change.
 * @property sourceMtimeUtc the date of the provider, which the prefilter of the next scan compares.
 * @property changeSeenAtUtc value for `IndexEntry.ChangeSeenAtUtc`.
 */
data class ScanCandidate(
    val relativePath: String,
    val size: Long,
    val mtimeUtc: Instant,
    val sourceMtimeUtc: Instant?,
    val changeSeenAtUtc: Instant?,
    val sha256: String,
)

/** A `client_*` incidence; [relativePath] is null when it is about the whole source. */
data class ScanIssue(val relativePath: String?, val code: String)

/** Receives what the scan finds as it goes, so that nothing has to be kept until the end. */
interface ScanSink {
    suspend fun candidate(candidate: ScanCandidate)

    suspend fun issue(issue: ScanIssue)
}

/**
 * @property complete every folder was listed, without stop nor failure. Only then may what was not seen
 *   be taken as missing, or the baseline be set.
 * @property entriesFound files listed that take part in the backup.
 */
data class ScanResult(
    val complete: Boolean,
    val stopped: Boolean,
    val entriesFound: Long,
    /** Volumes that listed at least one of the files of [entriesFound]. */
    val volumesFound: Set<String> = emptySet(),
)

data class ScanSettings(
    val hashAttempts: Int = 3,
    val batchSize: Int = 500,
    val bufferBytes: Int = 1024 * 1024,
)

/**
 * Full scan of one source: filters, prefilter and hash (app-android.md §6.2 and §6.3). It neither adds index
 * entries nor sets the baseline: it marks the ones it sees and forgets the ones that stopped taking part.
 */
class ScanEngine(
    private val gate: RunGate,
    private val clock: EngineClock,
    private val stop: StopSignal,
    private val settings: ScanSettings = ScanSettings(),
) {
    suspend fun scan(request: ScanRequest, permit: RunPermit, sink: ScanSink): ScanResult {
        val scan = Scan(request, permit, sink)
        return try {
            scan.run()
        } catch (_: LeaseLost) {
            ScanResult(complete = false, stopped = true, scan.entriesFound, scan.volumesFound)
        }
    }

    private inner class Scan(
        private val request: ScanRequest,
        private val permit: RunPermit,
        private val sink: ScanSink,
    ) {
        private val jobId = request.job.id
        private val sourceName = request.source.name
        private val reference = SourceRef(request.source.clientPath)
        private val matcher = JobFilterMatcher.forSource(request.job, request.source)
        private val marks = mutableListOf<String>()
        private val forgotten = mutableListOf<String>()

        /** Hashes of the server keys of the files seen: the whole paths would weigh far more. */
        private val seenKeys = HashSet<Long>()
        private var incomplete = false
        var entriesFound = 0L
            private set
        val volumesFound = mutableSetOf<String>()

        suspend fun run(): ScanResult {
            recordInSource { it.copy(lastScanComplete = false, lastScanAt = now()) }
            val stopped = try {
                enumerate()
                stop.isStopped
            } catch (_: Stopped) {
                flush()
                true
            }
            if (!stopped) forgetUnseen()
            val complete = !stopped && !incomplete
            if (complete) recordInSource { it.copy(lastScanComplete = true) }
            return ScanResult(complete, stopped, entriesFound, volumesFound)
        }

        private suspend fun enumerate() {
            checkStop()
            var failed = false
            val batch = ArrayList<SourceEntry>(settings.batchSize)
            request.reader.enumerate(reference, descend = { !matcher.isFolderExcluded(it) && !isOwn(it) })
                .catch { if (it is IOException || it is SecurityException) failed = true else throw it }
                .collect {
                    checkStop()
                    batch.add(it)
                    if (batch.size >= settings.batchSize) process(batch)
                }
            process(batch)
            if (failed) unreadable(null)
        }

        private suspend fun process(batch: MutableList<SourceEntry>) {
            if (batch.isEmpty()) return
            val known = gate.transaction(permit) {
                batch.mapNotNull { indexEntry(jobId, sourceName, it.relativePath) }.associateBy { it.relativePath }
            }
            for (entry in batch) {
                checkStop()
                consider(entry, known[entry.relativePath])
            }
            batch.clear()
            flush()
        }

        private fun isWanted(folder: String) = !matcher.isFolderExcluded(folder) && !isOwn(folder)

        private suspend fun consider(entry: SourceEntry, known: IndexEntry?) {
            val path = entry.relativePath
            // No `else`: a new type of entry must say here whether it is a file.
            when (entry.type) {
                EntryType.File, EntryType.Symlink -> Unit
                EntryType.UnreadableDirectory -> {
                    if (path.isEmpty()) unreadable(null) else if (isWanted(path)) unreadable(path)
                    return
                }
                // The path is the folder that holds the name: not a file, not a deletion, the scan stays complete.
                EntryType.UndecodableName -> {
                    if (path.isEmpty() || isWanted(path)) issue(path.ifEmpty { null }, ClientIssueCodes.INVALID_NAME)
                    return
                }
            }
            if (isOwn(path)) return forget(path)
            entriesFound++
            seenKeys.add(serverKeyHash(path))
            entry.volume?.let(volumesFound::add)
            val size = entry.size ?: 0
            when {
                entry.type == EntryType.Symlink -> {
                    if (matcher.isFileIncluded(path, 0)) issue(path, ClientIssueCodes.SYMLINK_SKIPPED)
                    forget(path)
                }
                !matcher.isFileIncluded(path, size) -> forget(path)
                !path.split('/').all(::isValidName) -> {
                    seen(path)
                    issue(path, ClientIssueCodes.INVALID_NAME)
                }
                !isWithinLimits(path) -> {
                    forget(path)
                    issue(path, ClientIssueCodes.PATH_TOO_LONG)
                }
                entry.virtual -> {
                    seen(path)
                    issue(path, ClientIssueCodes.CLOUD_PLACEHOLDER_SKIPPED)
                }
                size > request.limits.maxFileBytes -> tooLarge(path)
                known != null && isUnchanged(entry, known) -> seen(path)
                known != null && isMoved(entry, known) -> {
                    seen(path)
                    sink.candidate(candidate(path, Content.Stable(known.size, known.mtimeUtc, known.sha256!!), null))
                }
                else -> read(entry, known)
            }
        }

        private fun isUnchanged(entry: SourceEntry, known: IndexEntry) =
            known.state == IndexState.Confirmed && known.changeSeenAtUtc == null && entry.size == known.size &&
                entry.mtimeUtc != null && entry.mtimeUtc.toMillis() == known.mtimeUtc.toMillis()

        /** An entry that only changed its name or Device: it is sent again, with the hash it had. */
        private fun isMoved(entry: SourceEntry, known: IndexEntry) =
            known.lastResult == MOVED && known.copy(state = IndexState.Confirmed).let { it.sha256 != null && isUnchanged(entry, it) }

        private suspend fun read(entry: SourceEntry, known: IndexEntry?) {
            val path = entry.relativePath
            val content = try {
                cached(entry) ?: hash(path)
            } catch (_: IOException) {
                return skip(path, ClientIssueCodes.UNREADABLE)
            } catch (_: SecurityException) {
                return skip(path, ClientIssueCodes.UNREADABLE)
            }
            when (content) {
                Content.Changing -> skip(path, ClientIssueCodes.FILE_CHANGING)
                Content.TooLarge -> tooLarge(path)
                is Content.Stable -> {
                    // The size the provider claimed may not be the one of the bytes.
                    if (!matcher.isFileIncluded(path, content.size)) return forget(path)
                    if (known != null) seen(path)
                    sink.candidate(candidate(path, content, known))
                }
            }
        }

        private fun cached(entry: SourceEntry): Content? {
            val size = entry.size ?: return null
            val mtime = entry.mtimeUtc ?: return null
            return request.cache?.sha256(entry.relativePath, size, mtime)?.let { Content.Stable(size, mtime, it) }
        }

        /** Which date travels with the content (§4.4): the provider's one, unless it cannot tell the change apart. */
        private fun candidate(path: String, content: Content.Stable, known: IndexEntry?): ScanCandidate {
            val provider = content.mtimeUtc?.toMillis()
            val previous = known?.mtimeUtc?.toMillis()
            val mtime: Instant
            val changeSeen: Instant?
            if (known != null && known.sha256 == content.sha256) {
                val kept = known.changeSeenAtUtc?.takeIf { provider == null || provider == previous }
                changeSeen = kept
                mtime = kept ?: provider ?: known.mtimeUtc
            } else {
                // Without a date to compare with, a first content travels with the epoch (issue 0233).
                val changed = known?.sha256 != null && (provider == null || provider == previous)
                changeSeen = if (changed) now() else null
                mtime = changeSeen ?: provider ?: Instant.EPOCH
            }
            return ScanCandidate(path, content.size, mtime, provider, changeSeen, content.sha256)
        }

        private suspend fun hash(path: String): Content = withContext(Dispatchers.IO) {
            val digest = MessageDigest.getInstance("SHA-256")
            val buffer = ByteArray(settings.bufferBytes)
            repeat(settings.hashAttempts) {
                digest.reset()
                var bytes = 0L
                checkStop()
                val before = request.reader.openRead(reference, path)
                before.use { handle ->
                    while (true) {
                        checkStop()
                        coroutineContext.ensureActive()
                        val read = handle.stream.read(buffer)
                        if (read < 0) break
                        digest.update(buffer, 0, read)
                        bytes += read
                        if (bytes > request.limits.maxFileBytes) return@withContext Content.TooLarge
                    }
                }
                val after = request.reader.openRead(reference, path).also { it.close() }
                if (bytes == after.size && after.size == before.size && after.mtimeUtc == before.mtimeUtc) {
                    val sha256 = digest.digest().joinToString("") { byte -> "%02x".format(byte) }
                    return@withContext Content.Stable(bytes, after.mtimeUtc, sha256)
                }
            }
            Content.Changing
        }

        /**
         * Entries under folders that are no longer walked never show up, and a file seen under a name that
         * the server takes for that of an entry is the same Node: both are forgotten, never deleted.
         */
        private suspend fun forgetUnseen() {
            var afterPath: String? = null
            do {
                val page = gate.transaction(permit) {
                    indexEntries(jobId, sourceName, afterPath, settings.batchSize).also { entries ->
                        entries.filter {
                            it.lastSeenScanId != request.scanId &&
                                (!matcher.isFileIncluded(it.relativePath, it.size) || isOwn(it.relativePath) ||
                                    !isWithinLimits(it.relativePath) || serverKeyHash(it.relativePath) in seenKeys)
                        }.forEach { deleteIndexEntry(jobId, sourceName, it.relativePath) }
                    }
                }
                afterPath = page.lastOrNull()?.relativePath
            } while (page.size >= settings.batchSize)
        }

        /** The marks and removals of a batch are written together: a dead process leaves all of them or none. */
        private suspend fun flush() {
            if (marks.isEmpty() && forgotten.isEmpty()) return
            gate.transaction(permit) {
                for (path in marks) {
                    val entry = indexEntry(jobId, sourceName, path) ?: continue
                    putIndexEntry(entry.copy(lastSeenScanId = request.scanId))
                }
                forgotten.forEach { deleteIndexEntry(jobId, sourceName, it) }
            }
            marks.clear()
            forgotten.clear()
        }

        private suspend fun recordInSource(change: (SourceState) -> SourceState) {
            gate.transaction(permit) {
                sourceStates(jobId).firstOrNull { it.sourceName == sourceName }?.let { putSourceState(change(it)) }
            }
        }

        private fun seen(path: String) {
            marks.add(path)
        }

        private fun forget(path: String) {
            forgotten.add(path)
        }

        private suspend fun issue(path: String?, code: String) = sink.issue(ScanIssue(path, code))

        /** The file is there but cannot be sent now: what the index knows about it stays. */
        private suspend fun skip(path: String, code: String) {
            seen(path)
            issue(path, code)
        }

        private suspend fun tooLarge(path: String) {
            forget(path)
            issue(path, ClientIssueCodes.TOO_LARGE)
        }

        private suspend fun unreadable(path: String?) {
            incomplete = true
            issue(path, ClientIssueCodes.UNREADABLE)
        }

        private fun isOwn(path: String): Boolean {
            val segments = "${request.source.clientPath}/$path".lowercase().split('/')
            return segments.windowed(3).any { (android, area, app) ->
                android == "android" && (area == "data" || area == "media") && app == OWN_PACKAGE
            }
        }

        private fun isWithinLimits(path: String) =
            path.count { it == '/' } < request.limits.pathMaxSegments && nfc(path).length <= request.limits.pathMaxChars

        private fun checkStop() {
            if (stop.isStopped) throw Stopped()
        }

        private fun now() = clock.wallNow().toMillis()
    }

    private sealed interface Content {
        class Stable(val size: Long, val mtimeUtc: Instant?, val sha256: String) : Content

        object Changing : Content

        object TooLarge : Content
    }

    private class Stopped : Exception()

    private companion object {
        const val OWN_PACKAGE = "app.devicecloud.android"
        const val MAX_NAME_CHARS = 255

        fun Instant.toMillis(): Instant = truncatedTo(ChronoUnit.MILLIS)

        /**
         * How the server tells two names apart: NFC and upper case, one code point at a time (the rule of
         * `NodeName.Normalize`). FNV-1a of 64 bits: a collision only forgets an entry, it never deletes.
         */
        fun serverKeyHash(path: String): Long {
            var hash = -3750763034362895579L
            nfc(path).codePoints().forEach { hash = (hash xor Character.toUpperCase(it).toLong()) * 1099511628211L }
            return hash
        }

        fun nfc(text: String): String = Normalizer.normalize(text, Normalizer.Form.NFC)

        fun isValidName(name: String): Boolean {
            if (name == "." || name == "..") return false
            var i = 0
            while (i < name.length) {
                val char = name[i]
                if (char.isISOControl()) return false
                if (char.isSurrogate()) {
                    if (!char.isHighSurrogate() || i + 1 >= name.length || !name[i + 1].isLowSurrogate()) return false
                    i++
                }
                i++
            }
            return name.isNotEmpty() && nfc(name).length <= MAX_NAME_CHARS
        }
    }
}
