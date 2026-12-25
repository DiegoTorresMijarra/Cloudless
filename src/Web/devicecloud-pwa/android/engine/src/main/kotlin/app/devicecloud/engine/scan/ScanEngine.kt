package app.devicecloud.engine.scan

import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import java.time.Instant

/** One source of a Job, to be scanned by a Run identified by [scanId]. */
data class ScanRequest(
    val job: AgentJob,
    val source: AgentJobSource,
    val reader: SourceReader,
    val scanId: String,
    val limits: ProtocolLimits,
)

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
)

data class ScanSettings(
    val hashAttempts: Int = 3,
    val batchSize: Int = 500,
    val bufferBytes: Int = 1024 * 1024,
)

/** Full scan of one source: filters, prefilter and hash (app-android.md §6.2 and §6.3). */
class ScanEngine(
    private val gate: RunGate,
    private val clock: EngineClock,
    private val stop: StopSignal,
    private val settings: ScanSettings = ScanSettings(),
) {
    suspend fun scan(request: ScanRequest, permit: RunPermit, sink: ScanSink): ScanResult = ScanResult(false, false, 0)
}
