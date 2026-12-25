package app.devicecloud.engine.run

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
 * source. Entries go to the store as they are found, so that nothing grows in memory with the size of the plan; a
 * run cut here is given up and planned again.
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
        val entries = Entries(run, permit)
        val continuation = gate.transaction(permit) { pendingPlan(job.id, null, 1).isNotEmpty() }
        val kind = when {
            continuation -> {
                copyPending(job.id, entries, permit)
                RunKind.Continuation
            }
            else -> scan(run, job, limits, entries, permit)?.let { full ->
                if (full) RunKind.FullVerify else RunKind.Normal
            } ?: return null
        }
        entries.flush()
        split(run, limits.planMaxEntries, permit)
        val planned = run.copy(kind = kind, phase = RunPhase.Planning)
        gate.transaction(permit) { putRun(planned) }
        return planned
    }

    /** @return whether any source is being reconciled, or null when stopped. */
    private suspend fun scan(
        run: LocalRun,
        job: AgentJob,
        limits: ProtocolLimits,
        entries: Entries,
        permit: RunPermit,
    ): Boolean? {
        gate.transaction(permit) { renameSources(job) }
        var anyFull = false
        val scopes = mutableListOf<DeletionScope>()
        for (source in job.sources) {
            val full = gate.transaction(permit) { needsReconciliation(job, state(job.id, source.name)) }
            anyFull = anyFull || full
            val first = entries.next
            // Only a reconciliation has to remember what the scan reported, not to send it twice.
            val reported = if (full) HashSet<String>() else null
            val sink = object : ScanSink {
                override suspend fun candidate(candidate: ScanCandidate) {
                    reported?.add(candidate.relativePath)
                    entries.add(candidate.entry(run.id, source.name))
                }

                override suspend fun issue(issue: ScanIssue) {
                    issue.relativePath?.let { reported?.add(it) }
                    entries.issue(source.name, issue)
                }
            }
            val outcome = scanner.scan(ScanRequest(job, source, readers(source), run.scanId, limits), permit, sink)
            entries.flush()
            if (outcome.result.stopped) return null
            if (full) {
                gate.transaction(permit) {
                    state(job.id, source.name)?.let { putSourceState(it.copy(fullVerifyRequired = true)) }
                }
            }
            // An unreadable folder only blocks deletions and the baseline: what was seen is copied all the same.
            if (outcome.voided) {
                withdraw(run.id, first, permit)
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
                page.forEach { putIndexEntry(it.copy(sourceName = source.name)) }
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
        reported: Set<String>,
        entries: Entries,
        permit: RunPermit,
    ) {
        var after: String? = null
        do {
            val page = gate.transaction(permit) { indexEntries(run.jobId, sourceName, after, settings.batchSize) }
            page.filter {
                it.state == IndexState.Confirmed && it.lastSeenScanId == run.scanId && it.relativePath !in reported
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

    private suspend fun withdraw(runId: String, fromSeq: Long, permit: RunPermit) {
        eachEntry(runId, fromSeq - 1, permit) { putRunEntry(it.copy(result = WITHDRAWN)) }
    }

    /**
     * Leaves in the run what fits in one plan: files up to the limit, and deletions only when there is no file.
     * The rest waits in `LocalPendingPlan` for a continuation.
     */
    private suspend fun split(run: LocalRun, max: Int, permit: RunPermit) {
        var total = 0L
        var files = 0L
        eachEntry(run.id, null, permit) {
            if (it.result != WITHDRAWN) {
                total++
                if (it.kind == PlanItemKind.File) files++
            }
        }
        if (total <= max) return
        gate.transaction(permit) { deletePendingPlan(run.jobId) }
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
        var next = 0L
            private set
        private var issues = 0L
        private val buffer = mutableListOf<LocalRunEntry>()

        suspend fun add(entry: LocalRunEntry) {
            buffer += entry.copy(seq = next++)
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
