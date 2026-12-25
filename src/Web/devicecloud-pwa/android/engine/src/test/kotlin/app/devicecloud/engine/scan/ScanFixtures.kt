package app.devicecloud.engine.scan

import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.IndexEntry
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.ReadHandle
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.FakeFileSystem
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.platform.fakes.InMemorySourceReader
import app.devicecloud.engine.protocol.v1.AgentFilters
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.AgentSchedule
import app.devicecloud.engine.protocol.v1.DeleteMode
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.protocol.v1.ScheduleKind
import java.security.MessageDigest
import java.time.Instant
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.sync.Mutex

internal fun aJob(
    source: AgentJobSource = AgentJobSource("docs", "mem-tree://primary/Docs", null),
    filters: AgentFilters? = null,
) = AgentJob(
    id = "job-1",
    name = "Phone",
    revision = 1,
    enabled = true,
    deviceRootNodeId = "node-1",
    deleteMode = DeleteMode.entries.first(),
    schedule = AgentSchedule(ScheduleKind.entries.first(), 60, null, "UTC", false, false),
    sources = listOf(source),
    filters = filters,
    runRequested = false,
)

internal fun limits(chars: Int = 1024, segments: Int = 64, maxFileBytes: Long = 1L shl 30) = ProtocolLimits(
    batchMaxEntries = 500,
    batchMaxBytes = 1 shl 20,
    planMaxEntries = 100_000,
    pathMaxChars = chars,
    pathMaxSegments = segments,
    maxFileBytes = maxFileBytes,
    maxPatchBytes = 1 shl 20,
    maxConcurrentUploads = 1,
    requestsPerMinute = 600,
    tusRequestsPerMinute = 6000,
    runInactivityMinutes = 60,
    maxRunDays = 7,
    restoreRequestsPerMinute = 60,
    maxConcurrentRestoreDownloads = 1,
)

internal fun sha(bytes: ByteArray): String =
    MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }

internal class RecordingSink : ScanSink {
    val candidates = mutableListOf<ScanCandidate>()
    val issues = mutableListOf<ScanIssue>()

    override suspend fun candidate(candidate: ScanCandidate) {
        candidates += candidate
    }

    override suspend fun issue(issue: ScanIssue) {
        issues += issue
    }

    val paths get() = candidates.map { it.relativePath }.toSet()
}

/** Delegates to [real], recording what is opened; [onOpen] may replace what is returned. */
internal class SpyReader(private val real: SourceReader) : SourceReader by real {
    val opened = mutableListOf<String>()
    var onOpen: (suspend (String, ReadHandle) -> ReadHandle)? = null

    override fun enumerate(source: SourceRef, descend: (String) -> Boolean): Flow<SourceEntry> =
        real.enumerate(source, descend)

    override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle {
        opened += relativePath
        val handle = real.openRead(source, relativePath)
        return onOpen?.invoke(relativePath, handle) ?: handle
    }
}

/** A folder source `Docs` of the primary volume, with its index and a clock. */
internal class ScanWorld(val folder: String = "Docs") {
    val files = FakeFileSystem().apply { mount("primary"); mkdirs("primary", folder) }
    val store = InMemoryEngineStateStore()
    val clock = FakeEngineClock()
    var stop = StopController()
    val gate = RunGate(store, clock, "boot-1", mutex = Mutex())
    val memory = InMemorySourceReader(files)
    val reader = SpyReader(memory)
    val t0: Instant = Instant.parse("2025-05-01T10:00:00Z")
    var filters: AgentFilters? = null
    var limits = limits()
    var settings = ScanSettings()
    private var scans = 0

    fun write(path: String, text: String = path, mtime: Instant = t0) =
        files.write("primary", "$folder/$path", text.toByteArray(), mtime)

    fun index(
        path: String,
        text: String = path,
        mtime: Instant = t0,
        state: IndexState = IndexState.Confirmed,
    ) = put(IndexEntry("job-1", "docs", path, text.toByteArray().size.toLong(), mtime, sha(text.toByteArray()), state, null, "old", mtime, null))

    fun put(entry: IndexEntry) = runBlocking { store.transaction { putIndexEntry(entry) } }

    fun entry(path: String) = runBlocking { store.transaction { indexEntry("job-1", "docs", path) } }

    fun scan(
        sink: RecordingSink = RecordingSink(),
        reader: SourceReader = this.reader,
        source: AgentJobSource = AgentJobSource("docs", InMemorySourceReader.folder("primary", folder).clientPath, null),
    ): Pair<ScanResult, RecordingSink> = runBlocking {
        val request = ScanRequest(aJob(source, filters), source, reader, "scan-${++scans}", limits)
        withPermit { engine().scan(request, it, sink) } to sink
    }

    fun engine() = ScanEngine(gate, clock, stop, settings)

    suspend fun <T> withPermit(block: suspend (RunPermit) -> T): T {
        val permit = gate.tryAcquire(LeaseKind.values().first())!!
        return try {
            block(permit)
        } finally {
            gate.release(permit)
        }
    }

    /** What the run does with the server answers: the candidates become confirmed. */
    fun confirm(sink: RecordingSink) {
        for (c in sink.candidates) {
            put(
                IndexEntry(
                    "job-1", "docs", c.relativePath, c.size, c.sourceMtimeUtc ?: c.mtimeUtc, c.sha256,
                    IndexState.Confirmed, null, "scan-$scans", clock.wallNow(), c.changeSeenAtUtc,
                ),
            )
        }
    }
}
