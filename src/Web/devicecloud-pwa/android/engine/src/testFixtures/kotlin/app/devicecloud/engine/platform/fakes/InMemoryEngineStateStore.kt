package app.devicecloud.engine.platform.fakes

import java.time.Duration
import app.devicecloud.engine.platform.StateRetention
import java.time.Instant
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.AlertState
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.IndexEntry
import app.devicecloud.engine.platform.JobCopy
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.LocalRunBatch
import app.devicecloud.engine.platform.LocalRunEntry
import app.devicecloud.engine.platform.LocalRunIssue
import app.devicecloud.engine.platform.PendingPlanItem
import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.RunLease
import app.devicecloud.engine.platform.SourceState
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StatusNote
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.util.concurrent.atomic.AtomicInteger

/** Every transaction works on a copy of the tables, which replaces them only when it ends well. */
class InMemoryEngineStateStore : EngineStateStore {
    private val mutex = Mutex()
    private val reads = AtomicInteger()
    private var tables = Tables(reads)

    /** Times the issues of a run have been read: each one walks all of them. */
    val issueReads get() = reads.get()

    override suspend fun <T> transaction(block: StateTransaction.() -> T): T = mutex.withLock {
        val work = tables.copy()
        val result = work.block()
        tables = work
        result
    }

    private class Tables(
        val reads: AtomicInteger,
        val config: MutableMap<String, String> = HashMap(),
        val jobs: MutableMap<String, JobCopy> = LinkedHashMap(),
        val sources: MutableMap<Pair<String, String>, SourceState> = HashMap(),
        val index: MutableMap<Triple<String, String, String>, IndexEntry> = HashMap(),
        val runs: MutableMap<String, LocalRun> = HashMap(),
        val batches: MutableMap<Pair<String, Long>, LocalRunBatch> = HashMap(),
        val entries: MutableMap<Pair<String, Long>, LocalRunEntry> = HashMap(),
        val issues: MutableMap<Pair<String, Long>, LocalRunIssue> = HashMap(),
        val plan: MutableMap<Pair<String, Long>, PendingPlanItem> = HashMap(),
        var lease: RunLease? = null,
        val userRuns: MutableMap<String, PendingUserRun> = HashMap(),
        val alerts: MutableMap<Pair<AlertKind, String>, AlertState> = HashMap(),
        val updates: MutableMap<String, String> = HashMap(),
        val notes: MutableMap<String, StatusNote> = LinkedHashMap(),
    ) : StateTransaction {
        fun copy() = Tables(
            reads, HashMap(config), LinkedHashMap(jobs), HashMap(sources), HashMap(index), HashMap(runs),
            HashMap(batches), HashMap(entries), HashMap(issues), HashMap(plan), lease, HashMap(userRuns),
            HashMap(alerts), HashMap(updates), LinkedHashMap(notes),
        )

        override fun config(key: String) = config[key]

        override fun putConfig(key: String, value: String?) {
            if (value == null) config.remove(key) else config[key] = value
        }

        override fun jobs() = jobs.values.toList()

        override fun replaceJobs(jobs: List<JobCopy>) {
            this.jobs.clear()
            jobs.forEach { this.jobs[it.jobId] = it }
        }

        override fun sourceStates(jobId: String) =
            sources.values.filter { it.jobId == jobId }.sortedBy { it.sourcePosition }

        override fun putSourceState(state: SourceState) {
            sources[state.jobId to state.sourceName] = state
        }

        override fun deleteSource(jobId: String, sourceName: String) {
            sources.remove(jobId to sourceName)
            index.keys.removeAll { it.first == jobId && it.second == sourceName }
        }

        override fun indexEntry(jobId: String, sourceName: String, relativePath: String) =
            index[Triple(jobId, sourceName, relativePath)]

        override fun indexEntries(jobId: String, sourceName: String, afterPath: String?, limit: Int) =
            index.values
                .filter { it.jobId == jobId && it.sourceName == sourceName }
                .filter { afterPath == null || compareUtf8(it.relativePath, afterPath) > 0 }
                .sortedWith { a, b -> compareUtf8(a.relativePath, b.relativePath) }
                .take(limit)

        override fun putIndexEntry(entry: IndexEntry) {
            index[Triple(entry.jobId, entry.sourceName, entry.relativePath)] = entry
        }

        override fun deleteIndexEntry(jobId: String, sourceName: String, relativePath: String) {
            index.remove(Triple(jobId, sourceName, relativePath))
        }

        override fun run(id: String) = runs[id]

        override fun runs(jobId: String) =
            runs.values.filter { it.jobId == jobId }.sortedByDescending { it.startedAt }

        override fun runs(jobId: String, offset: Int, limit: Int) = runs(jobId).drop(offset).take(limit)

        override fun lastRunStart(jobId: String, notAfter: Instant?) =
            runs(jobId).firstOrNull { notAfter == null || it.startedAt <= notAfter }?.startedAt

        override fun prune(listedJobIds: Set<String>, now: Instant) {
            val finished = runs.values.filter { it.phase.isFinal }.mapTo(HashSet()) { it.id }
            batches.keys.removeAll { it.first in finished }
            entries.keys.removeAll { it.first in finished }
            runs.values.map { it.jobId }.distinct()
                .flatMap { runs(it).drop(StateRetention.RUNS_PER_JOB) }
                .filter { it.phase.isFinal }
                .forEach { deleteRun(it.id) }
            listedJobIds.forEach { config.remove(StateRetention.ABSENT_SINCE + it) }
            val withState = buildSet {
                sources.keys.forEach { add(it.first) }
                index.keys.forEach { add(it.first) }
                runs.values.forEach { add(it.jobId) }
                plan.keys.forEach { add(it.first) }
            }
            val unfinished = unfinishedRuns().mapTo(HashSet()) { it.jobId }
            (withState - listedJobIds).forEach { jobId ->
                val key = StateRetention.ABSENT_SINCE + jobId
                val since = config[key]?.let(Instant::parse)
                if (since == null) {
                    config[key] = now.toString()
                } else if (jobId !in unfinished && Duration.between(since, now) >= StateRetention.AGE) {
                    deleteJobData(jobId)
                    config.remove(key)
                }
            }
        }

        override fun unfinishedRuns() = runs.values.filterNot { it.phase.isFinal }.sortedBy { it.startedAt }

        override fun putRun(run: LocalRun) {
            runs[run.id] = run
        }

        override fun deleteRun(id: String) {
            runs.remove(id)
            batches.keys.removeAll { it.first == id }
            entries.keys.removeAll { it.first == id }
            issues.keys.removeAll { it.first == id }
        }

        override fun runBatches(localRunId: String) =
            batches.values.filter { it.localRunId == localRunId }.sortedBy { it.seq }

        override fun putRunBatch(batch: LocalRunBatch) {
            batches[batch.localRunId to batch.seq] = batch
        }

        override fun runEntries(localRunId: String, afterSeq: Long?, limit: Int) = entries.values
            .filter { it.localRunId == localRunId && (afterSeq == null || it.seq > afterSeq) }
            .sortedBy { it.seq }
            .take(limit)

        override fun putRunEntry(entry: LocalRunEntry) {
            entries[entry.localRunId to entry.seq] = entry
        }

        override fun runIssues(localRunId: String): List<LocalRunIssue> {
            reads.incrementAndGet()
            return issues.values.filter { it.localRunId == localRunId }.sortedBy { it.seq }
        }

        override fun putRunIssue(issue: LocalRunIssue) {
            issues[issue.localRunId to issue.seq] = issue
        }

        override fun deleteRunIssues(localRunId: String) {
            issues.keys.removeAll { it.first == localRunId }
        }

        override fun pendingPlan(jobId: String, afterSeq: Long?, limit: Int) = plan.values
            .filter { it.jobId == jobId && (afterSeq == null || it.seq > afterSeq) }
            .sortedBy { it.seq }
            .take(limit)

        override fun putPendingPlanItem(item: PendingPlanItem) {
            plan[item.jobId to item.seq] = item
        }

        override fun deletePendingPlan(jobId: String) {
            plan.keys.removeAll { it.first == jobId }
        }

        override fun runLease() = lease

        override fun putRunLease(lease: RunLease?) {
            this.lease = lease
        }

        override fun pendingUserRuns() = userRuns.values.sortedBy { it.requestedAt }

        override fun putPendingUserRun(run: PendingUserRun) {
            userRuns[run.jobId] = run
        }

        override fun deletePendingUserRun(jobId: String) {
            userRuns.remove(jobId)
        }

        override fun alertState(kind: AlertKind, key: String) = alerts[kind to key]

        override fun putAlertState(state: AlertState) {
            alerts[state.kind to state.key] = state
        }

        override fun deleteAlertState(kind: AlertKind, key: String) {
            alerts.remove(kind to key)
        }

        override fun updateState(key: String) = updates[key]

        override fun putUpdateState(key: String, value: String?) {
            if (value == null) updates.remove(key) else updates[key] = value
        }

        override fun statusNotes() = notes.values.toList()

        override fun putStatusNote(note: StatusNote) {
            notes[note.key] = note
        }

        override fun deleteStatusNote(key: String) {
            notes.remove(key)
        }

        override fun deleteJobData(jobId: String) {
            jobs.remove(jobId)
            sources.keys.removeAll { it.first == jobId }
            index.keys.removeAll { it.first == jobId }
            runs.values.filter { it.jobId == jobId }.map { it.id }.forEach { deleteRun(it) }
            deletePendingPlan(jobId)
            userRuns.remove(jobId)
        }

        override fun deleteBackupData() {
            listOf(jobs, sources, index, runs, batches, entries, issues, plan, userRuns, alerts, notes).forEach { it.clear() }
        }

        override fun deleteAll() {
            listOf(config, jobs, sources, index, runs, batches, entries, issues, plan, userRuns, alerts, updates, notes)
                .forEach { it.clear() }
        }

        /** SQLite `BINARY` order. */
        private fun compareUtf8(a: String, b: String): Int {
            val left = a.toByteArray()
            val right = b.toByteArray()
            for (i in 0 until minOf(left.size, right.size)) {
                val difference = (left[i].toInt() and 0xff) - (right[i].toInt() and 0xff)
                if (difference != 0) return difference
            }
            return left.size - right.size
        }
    }
}
