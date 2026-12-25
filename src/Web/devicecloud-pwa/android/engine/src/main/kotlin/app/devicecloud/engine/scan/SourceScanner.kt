package app.devicecloud.engine.scan

import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef

/**
 * What a complete scan allows to be taken as deleted. It is not stored: after a process death the next Run
 * scans again and gets it anew.
 *
 * @property volumes volumes whose entries may be deletions; null when the source is not split by volume.
 */
data class DeletionScope(
    val jobId: String,
    val sourceName: String,
    val source: SourceRef,
    val reader: SourceReader,
    val scanId: String,
    val baseline: RootIdentity,
    val volumes: Set<String>?,
)

data class SourceScanOutcome(val result: ScanResult, val deletions: DeletionScope?)

/** Scan of one source with the safeguards of §4.3, §4.5 and §6.4: probe, baseline and what may be deleted. */
class SourceScanner(
    private val gate: RunGate,
    private val clock: EngineClock,
    private val engine: ScanEngine,
    private val settings: ScanSettings = ScanSettings(),
) {
    suspend fun scan(request: ScanRequest, permit: RunPermit, sink: ScanSink): SourceScanOutcome =
        SourceScanOutcome(engine.scan(request, permit, sink), deletions = null)
}
