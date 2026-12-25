package app.devicecloud.engine.run

import app.devicecloud.engine.scan.HashCache
import app.devicecloud.engine.scan.unconfirmed
import app.devicecloud.engine.platform.SourceKind
import app.devicecloud.engine.platform.RootIdentity
import org.json.JSONObject
import org.json.JSONArray
import java.time.Instant
import java.security.MessageDigest
import java.nio.ByteBuffer
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.LocalRunEntry
import app.devicecloud.engine.platform.LocalRunIssue
import app.devicecloud.engine.platform.PendingPlanItem
import app.devicecloud.engine.platform.PlanItemKind
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceState
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.scan.DeletionDetector
import app.devicecloud.engine.scan.DeletionScope
import app.devicecloud.engine.scan.ScanCandidate
import app.devicecloud.engine.scan.ScanIssue
import app.devicecloud.engine.scan.ScanRequest
import app.devicecloud.engine.scan.ScanSettings
import app.devicecloud.engine.scan.ScanSink
import app.devicecloud.engine.scan.reportEmptyFolders
import app.devicecloud.engine.scan.SourceScanner
import app.devicecloud.engine.schedule.Scheduler

/**
 * Saves the plan of a run that is in [RunPhase.Scanning]: what was left of the previous one or else a scan of every
 * source. Entries go to the store as they are found. A run cut here is scanned again, but the hashes it had saved
 * are reused, so that every slice gets further.
 */
internal class PlanBuilder(
    private val gate: RunGate,
    private val scanner: SourceScanner,
    private val detector: DeletionDetector,
    private val clock: EngineClock,
    private val readers: (AgentJobSource) -> SourceReader,
    private val settings: ScanSettings,
) {
    /** @return the run ready to be sent, or null when a stop cut the scan. */
    suspend fun build(run: LocalRun, job: AgentJob, limits: ProtocolLimits, permit: RunPermit): LocalRun? {
        val stats = JSONObject(run.statsJson ?: "{}")
        val entries = Entries(run, permit)
        gate.transaction(permit) {
            // Cut while splitting: what was left for a continuation is only a part.
            if (stats.optBoolean(SPLITTING)) deletePendingPlan(job.id)
            deleteRunIssues(run.id)
        }
        stats.remove(SPLITTING)
        entries.load()
        val continuation = gate.transaction(permit) { pendingPlan(job.id, null, 1).isNotEmpty() }
        val kind = when {
            continuation -> {
                copyPending(job.id, entries, permit)
                RunKind.Continuation
            }
            else -> scan(run, job, limits, entries, stats, permit)?.let { full ->
                if (full) RunKind.FullVerify else RunKind.Normal
            } ?: return null
        }
        entries.flush()
        split(run, stats, limits.planMaxEntries, permit)
        val planned = run.copy(kind = kind, phase = RunPhase.Planning, statsJson = null)
        gate.transaction(permit) { putRun(planned) }
        return planned
    }

    /** @return whether any source is being reconciled, or null when stopped. */
    private suspend fun scan(
        run: LocalRun,
        job: AgentJob,
        limits: ProtocolLimits,
        entries: Entries,
        stats: JSONObject,
        permit: RunPermit,
    ): Boolean? {
        val roots = stats.optJSONObject(ROOTS) ?: JSONObject().also { stats.put(ROOTS, it) }
        gate.transaction(permit) { renameSources(job) }
        var anyFull = false
        val scopes = mutableListOf<DeletionScope>()
        for (source in job.sources) {
            val full = gate.transaction(permit) { needsReconciliation(job, state(job.id, source.name)) }
            anyFull = anyFull || full
            // Only a reconciliation has to remember what the scan reported, not to send it twice.
            val reported = if (full) HashSet<PathKey>() else null
            val sink = object : ScanSink {
                override suspend fun candidate(candidate: ScanCandidate) {
                    reported?.add(PathKey.of(candidate.relativePath))
                    entries.add(candidate.entry(run.id, source.name))
                }

                override suspend fun issue(issue: ScanIssue) {
                    issue.relativePath?.let { reported?.add(PathKey.of(it)) }
                    entries.issue(source.name, issue)
                }
            }
            val reader = readers(source)
            val cache = SourceCache(entries::saved, source, reader.kind == SourceKind.MediaStore, roots) {
                gate.transaction(permit) { putRun(run.copy(statsJson = stats.toString())) }
            }
            val request = ScanRequest(job, source, reader, run.scanId, limits, cache)
            val outcome = scanner.scan(request, permit, sink)
            entries.flush()
            if (outcome.result.stopped) return null
            if (full) {
                gate.transaction(permit) {
                    state(job.id, source.name)?.let { putSourceState(it.copy(fullVerifyRequired = true)) }
                }
            }
            // An unreadable folder only blocks deletions and the baseline: what was seen is copied all the same.
            if (outcome.voided) {
                roots.remove(source.name)
                gate.transaction(permit) { putRun(run.copy(statsJson = stats.toString())) }
                withdraw(run.id, source.name, permit)
                continue
            }
            if (reported != null) addUnchanged(run, source.name, reported, entries, permit)
            outcome.deletions?.let(scopes::add)
        }
        // Deletions go after every file, so that a move is linked before the old path goes away.
        for (scope in scopes) {
            var after: String? = null
            do {
                val batch = detector.nextBatch(scope, permit, after)
                batch.paths.forEach { entries.add(deletion(run.id, scope.sourceName, it)) }
                gate.transaction(permit) { reportEmptyFolders(run.id, scope.sourceName, batch.emptyFolders) }
                after = batch.next
            } while (after != null)
        }
        return anyFull
    }

    private fun needsReconciliation(job: AgentJob, state: SourceState?): Boolean {
        val last = state?.lastFullVerifyAt ?: return true
        val now = clock.wallNow()
        return state.fullVerifyRequired ||
            state.deviceRootNodeId != job.deviceRootNodeId ||
            !now.isBefore(last.plus(Scheduler.FULL_VERIFY_INTERVAL)) ||
            last.isAfter(now.plus(Scheduler.CLOCK_SKEW))
    }

    /** A source that only changed its name keeps what is known of it, and is reconciled under the new one. */
    private fun StateTransaction.renameSources(job: AgentJob) {
        val states = sourceStates(job.id)
        val names = job.sources.map { it.name }.toSet()
        job.sources.forEachIndexed { position, source ->
            if (states.any { it.sourceName == source.name }) return@forEachIndexed
            val old = states.firstOrNull {
                it.sourceName !in names && it.sourcePosition == position && it.clientPath == source.clientPath
            } ?: return@forEachIndexed
            var after: String? = null
            do {
                val page = indexEntries(job.id, old.sourceName, after, settings.batchSize)
                page.forEach { putIndexEntry((it.unconfirmed() ?: it).copy(sourceName = source.name)) }
                after = page.lastOrNull()?.relativePath
            } while (page.size >= settings.batchSize)
            deleteSource(job.id, old.sourceName)
            deleteStatusNote("source_suspicious_empty:${job.id}:${old.sourceName}")
            putSourceState(old.copy(sourceName = source.name, fullVerifyRequired = true))
        }
    }

    /** The files the scan saw as they were: a reconciliation sends them with the hash of the index. */
    private suspend fun addUnchanged(
        run: LocalRun,
        sourceName: String,
        reported: Set<PathKey>,
        entries: Entries,
        permit: RunPermit,
    ) {
        var after: String? = null
        do {
            val page = gate.transaction(permit) { indexEntries(run.jobId, sourceName, after, settings.batchSize) }
            page.filter {
                it.state == IndexState.Confirmed && it.lastSeenScanId == run.scanId &&
                    PathKey.of(it.relativePath) !in reported
            }.forEach {
                entries.add(
                    LocalRunEntry(
                        localRunId = run.id,
                        seq = 0,
                        sourceName = sourceName,
                        relativePath = it.relativePath,
                        kind = PlanItemKind.File,
                        size = it.size,
                        mtimeUtc = it.changeSeenAtUtc ?: it.mtimeUtc,
                        sha256 = it.sha256 ?: return@forEach,
                        entryId = null,
                        result = null,
                        uploadId = null,
                        tusLocation = null,
                        attempts = 0,
                        sourceMtimeUtc = it.mtimeUtc,
                        changeSeenAtUtc = it.changeSeenAtUtc,
                    ),
                )
            }
            after = page.lastOrNull()?.relativePath
        } while (page.size >= settings.batchSize)
    }

    private suspend fun copyPending(jobId: String, entries: Entries, permit: RunPermit) {
        var after: Long? = null
        do {
            val page = gate.transaction(permit) { pendingPlan(jobId, after, settings.batchSize) }
            page.forEach {
                entries.add(
                    LocalRunEntry(
                        entries.runId, 0, it.sourceName, it.relativePath, it.kind, it.size, it.mtimeUtc, it.sha256,
                        null, null, null, null, 0, it.sourceMtimeUtc, it.changeSeenAtUtc,
                    ),
                )
            }
            after = page.lastOrNull()?.seq
        } while (page.size >= settings.batchSize)
        entries.flush()
        gate.transaction(permit) { deletePendingPlan(jobId) }
    }

    private suspend fun withdraw(runId: String, sourceName: String, permit: RunPermit) {
        eachEntry(runId, null, permit) {
            if (it.sourceName == sourceName) putRunEntry(it.copy(result = WITHDRAWN))
        }
    }

    /**
     * Leaves in the run what fits in one plan: files up to the limit, and deletions only when there is no file.
     * The rest waits in `LocalPendingPlan` for a continuation.
     */
    private suspend fun split(run: LocalRun, stats: JSONObject, max: Int, permit: RunPermit) {
        var total = 0L
        var files = 0L
        eachEntry(run.id, null, permit) {
            if (it.result != WITHDRAWN) {
                total++
                if (it.kind == PlanItemKind.File) files++
            }
        }
        if (total <= max) return
        stats.put(SPLITTING, true)
        gate.transaction(permit) {
            putRun(run.copy(statsJson = stats.toString()))
            deletePendingPlan(run.jobId)
        }
        var taken = 0
        var moved = 0L
        eachEntry(run.id, null, permit) {
            if (it.result == WITHDRAWN) return@eachEntry
            if (taken < max && (files == 0L || it.kind == PlanItemKind.File)) {
                taken++
                return@eachEntry
            }
            putPendingPlanItem(
                PendingPlanItem(
                    run.jobId, moved++, it.sourceName, it.relativePath, it.kind, it.size, it.mtimeUtc, it.sha256,
                    it.sourceMtimeUtc, it.changeSeenAtUtc,
                ),
            )
            putRunEntry(it.copy(result = WITHDRAWN))
        }
    }

    private suspend fun eachEntry(
        runId: String,
        afterSeq: Long?,
        permit: RunPermit,
        block: StateTransaction.(LocalRunEntry) -> Unit,
    ) {
        var after = afterSeq
        do {
            val page = gate.transaction(permit) {
                runEntries(runId, after, settings.batchSize).onEach { block(it) }
            }
            after = page.lastOrNull()?.seq
        } while (page.size >= settings.batchSize)
    }

    private fun StateTransaction.state(jobId: String, sourceName: String) =
        sourceStates(jobId).firstOrNull { it.sourceName == sourceName }

    private fun ScanCandidate.entry(runId: String, sourceName: String) = LocalRunEntry(
        runId, 0, sourceName, relativePath, PlanItemKind.File, size, mtimeUtc, sha256,
        null, null, null, null, 0, sourceMtimeUtc, changeSeenAtUtc,
    )

    private fun deletion(runId: String, sourceName: String, path: String) = LocalRunEntry(
        runId, 0, sourceName, path, PlanItemKind.Deletion, null, null, null, null, null, null, null, 0,
    )

    /** Numbers the entries of the run and saves them by chunks. */
    private inner class Entries(run: LocalRun, private val permit: RunPermit) {
        val runId = run.id
        private var next = 0L
        private val saved = HashMap<PathKey, Saved>()
        private var issues = 0L
        private val buffer = mutableListOf<LocalRunEntry>()

        /**
         * Takes what an earlier slice saved: every row is withdrawn until this scan finds its file again, and
         * then it is written over with the same number.
         */
        suspend fun load() {
            eachEntry(runId, null, permit) {
                next = maxOf(next, it.seq + 1)
                if (it.kind == PlanItemKind.File && it.sha256 != null && it.size != null) {
                    saved[PathKey.of(it.sourceName, it.relativePath)] =
                        Saved(it.seq, it.size, it.sourceMtimeUtc, it.sha256)
                }
                if (it.result != WITHDRAWN) putRunEntry(it.copy(result = WITHDRAWN))
            }
        }

        fun saved(sourceName: String, relativePath: String): Saved? = saved[PathKey.of(sourceName, relativePath)]

        suspend fun add(entry: LocalRunEntry) {
            val old = if (entry.kind == PlanItemKind.File) {
                saved(entry.sourceName, entry.relativePath)?.takeUnless { it.taken }?.also { it.taken = true }
            } else {
                null
            }
            buffer += entry.copy(seq = old?.seq ?: next++)
            if (buffer.size >= settings.batchSize) flush()
        }

        suspend fun issue(sourceName: String, issue: ScanIssue) {
            val row = LocalRunIssue(runId, issues++, sourceName, issue.relativePath, issue.code)
            gate.transaction(permit) { putRunIssue(row) }
        }

        suspend fun flush() {
            if (buffer.isEmpty()) return
            gate.transaction(permit) { buffer.forEach { putRunEntry(it) } }
            buffer.clear()
        }
    }
}

private const val ROOTS = "roots"
private const val SPLITTING = "splitting"

/** A path, or a source and a path, in 16 bytes: the whole ones of a large plan would weigh far more. */
internal data class PathKey(val high: Long, val low: Long) {
    companion object {
        fun of(vararg parts: String): PathKey {
            val hash = ByteBuffer.wrap(MessageDigest.getInstance("SHA-256").digest(parts.joinToString("\u0000").toByteArray()))
            return PathKey(hash.long, hash.long)
        }
    }
}

private class Saved(val seq: Long, val size: Long, val mtimeUtc: Instant?, val sha256: String) {
    var taken = false
}

/**
 * The hashes this run already read of a source. They count only while it is the same source: the same `clientPath`
 * and, except on MediaStore, where a change does not make its files other ones, the same root identity.
 */
private class SourceCache(
    private val saved: (String, String) -> Saved?,
    private val source: AgentJobSource,
    private val byVolume: Boolean,
    private val roots: JSONObject,
    private val persist: suspend () -> Unit,
) : HashCache {
    private var usable = false

    override suspend fun root(identity: RootIdentity) {
        val now = JSONArray().put(source.clientPath)
        if (!byVolume) now.put(identity.root.orEmpty()).put(identity.volumes.toSortedMap().toString())
        usable = roots.optString(source.name) == now.toString()
        roots.put(source.name, now.toString())
        persist()
    }

    override fun sha256(relativePath: String, size: Long, mtimeUtc: Instant): String? {
        if (!usable) return null
        return saved(source.name, relativePath)?.takeIf {
            it.size == size && it.mtimeUtc?.toEpochMilli() == mtimeUtc.toEpochMilli()
        }?.sha256
    }
}
