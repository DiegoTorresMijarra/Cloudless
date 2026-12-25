package app.devicecloud.engine.scan

import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit

/** @property next value of `afterPath` for the following batch; null when there is nothing left. */
data class DeletionBatch(val paths: List<String>, val next: String?)

/** Deletions of a source, checked on disk one batch at a time, just before each one is sent (§6.4). */
class DeletionDetector(
    private val gate: RunGate,
    private val settings: ScanSettings = ScanSettings(),
) {
    suspend fun nextBatch(scope: DeletionScope, permit: RunPermit, afterPath: String?): DeletionBatch =
        DeletionBatch(emptyList(), next = null)
}
