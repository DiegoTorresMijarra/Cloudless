package app.devicecloud.engine.scan

import app.devicecloud.engine.gate.LeaseLost
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import java.io.IOException

/** @property next value of `afterPath` for the following batch; null when there is nothing left. */
data class DeletionBatch(val paths: List<String>, val next: String?)

/**
 * Deletions of a source, checked on disk one batch at a time, just before each one is sent (§6.4). The candidates
 * are read from the index page by page: the confirmed entries that the scan of the scope did not see.
 */
class DeletionDetector(
    private val gate: RunGate,
    private val settings: ScanSettings = ScanSettings(),
) {
    /** The returned paths may be fewer than a page, even none, while [DeletionBatch.next] is not null. */
    suspend fun nextBatch(scope: DeletionScope, permit: RunPermit, afterPath: String?): DeletionBatch {
        val page = try {
            gate.transaction(permit) {
                indexEntries(scope.jobId, scope.sourceName, afterPath, settings.batchSize)
            }
        } catch (_: LeaseLost) {
            return DeletionBatch(emptyList(), next = null)
        }
        val candidates = page.filter {
            it.state == IndexState.Confirmed && it.lastSeenScanId != scope.scanId &&
                (scope.volumes == null || scope.reader.volumeOf(it.relativePath) in scope.volumes)
        }.map { it.relativePath }
        val next = if (page.size >= settings.batchSize) page.last().relativePath else null
        return DeletionBatch(missing(scope, candidates), next)
    }

    /** Only what is certainly gone: a name without an answer is not known to be missing. */
    private suspend fun missing(scope: DeletionScope, candidates: List<String>): List<String> {
        val probe = ProbeCache(mapOf(scope.source to scope.baseline))
        val gone = HashSet<String>()
        candidates.groupBy { it.substringBeforeLast('/', "") }.forEach { (folder, paths) ->
            val names = paths.associateBy { it.substringAfterLast('/') }
            val checks = try {
                scope.reader.confirmMissing(scope.source, folder, names.keys, probe)
            } catch (_: IOException) {
                emptyMap()
            } catch (_: SecurityException) {
                emptyMap()
            }
            names.forEach { (name, path) -> if (checks[name] == MissingCheck.Missing) gone.add(path) }
        }
        return candidates.filter { it in gone }
    }
}
