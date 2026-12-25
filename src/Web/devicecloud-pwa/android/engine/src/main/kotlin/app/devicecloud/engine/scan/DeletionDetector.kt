package app.devicecloud.engine.scan

import app.devicecloud.engine.gate.LeaseLost
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.AccessState
import app.devicecloud.engine.platform.BaselineState
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.LastProbe
import app.devicecloud.engine.platform.LocalRunIssue
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.SourceKind
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.ClientIssueCodes
import app.devicecloud.engine.protocol.v1.DeleteMode
import java.io.IOException

/**
 * @property next value of `afterPath` for the following batch; null when there is nothing left.
 * @property emptyFolders folders with candidates that are listed empty (`""` is the root): nothing under them
 *   is deleted, and the run reports them.
 */
data class DeletionBatch(val paths: List<String>, val next: String?, val emptyFolders: Set<String> = emptySet())

/**
 * Records one `client_source_suspicious_empty` issue for each of [folders] that the run has not reported yet.
 * It reads what is stored, so that it holds over several batches and processes.
 */
internal fun StateTransaction.reportEmptyFolders(runId: String, sourceName: String, folders: Set<String>) {
    if (folders.isEmpty()) return
    val issues = runIssues(runId)
    val reported = issues.filter { it.sourceName == sourceName && it.code == ClientIssueCodes.SOURCE_SUSPICIOUS_EMPTY }
        .map { it.relativePath }.toSet()
    var seq = (issues.maxOfOrNull { it.seq } ?: -1L) + 1
    folders.map { it.ifEmpty { null } }.filter { it !in reported }.forEach {
        putRunIssue(LocalRunIssue(runId, seq++, sourceName, it, ClientIssueCodes.SOURCE_SUSPICIOUS_EMPTY))
    }
}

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
        return missing(scope, candidates).copy(next = next)
    }

    /**
     * Checks again, just before they are sent, the deletions of a plan saved earlier, maybe by another process. None
     * is returned when what is stored of the source no longer allows deletions. The whole list is checked, so
     * [DeletionBatch.next] is null.
     */
    suspend fun stillMissing(
        job: AgentJob,
        source: AgentJobSource,
        reader: SourceReader,
        paths: List<String>,
        permit: RunPermit,
    ): DeletionBatch {
        val nothing = DeletionBatch(emptyList(), next = null)
        val state = gate.transaction(permit) { sourceStates(job.id).firstOrNull { it.sourceName == source.name } }
        val baseline = state?.rootIdentity ?: return nothing
        val byVolume = reader.kind == SourceKind.MediaStore
        val allowed = job.deleteMode == DeleteMode.PROPAGATE &&
            state.clientPath == source.clientPath &&
            state.deviceRootNodeId == job.deviceRootNodeId &&
            state.baseline == BaselineState.Established &&
            state.accessState == AccessState.Ok &&
            state.lastScanComplete &&
            (byVolume || state.lastProbe != LastProbe.SuspiciousEmpty)
        if (!allowed) return nothing
        val volumes = if (byVolume) baseline.volumes.keys else null
        val scope = DeletionScope(job.id, source.name, SourceRef(source.clientPath), reader, "", baseline, volumes)
        return missing(scope, paths.filter { volumes == null || reader.volumeOf(it) in volumes })
    }

    /** The highest ancestor that the same emptying accounts for, so that a whole tree is told once. */
    private suspend fun emptiedRoot(scope: DeletionScope, folder: String, probe: ProbeCache): String {
        var current = folder
        while (current.isNotEmpty()) {
            val parent = current.substringBeforeLast('/', "")
            val name = current.substringAfterLast('/')
            val check = try {
                scope.reader.confirmMissing(scope.source, parent, setOf(name), probe)[name]
            } catch (_: IOException) {
                null
            } catch (_: SecurityException) {
                null
            }
            if (check != MissingCheck.EmptyFolder) break
            current = parent
        }
        return current
    }

    /** Only what is certainly gone: a name without an answer is not known to be missing. */
    private suspend fun missing(scope: DeletionScope, candidates: List<String>): DeletionBatch {
        val probe = ProbeCache(mapOf(scope.source to scope.baseline))
        val gone = HashSet<String>()
        val empty = LinkedHashSet<String>()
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
            if (MissingCheck.EmptyFolder in checks.values) empty.add(emptiedRoot(scope, folder, probe))
        }
        return DeletionBatch(candidates.filter { it in gone }, next = null, emptyFolders = empty)
    }
}
