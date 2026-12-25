package app.devicecloud.engine.platform

import java.time.Duration
import java.time.Instant

/** Local state (app-android.md §5.2). The plugin implements it on the framework SQLite. */
interface EngineStateStore {
    /**
     * Runs [block] atomically and isolated from every other transaction (`BEGIN IMMEDIATE`): if it
     * throws, nothing changes and the exception is rethrown. The receiver is not valid afterwards.
     */
    suspend fun <T> transaction(block: StateTransaction.() -> T): T
}

/** The state was written by a newer APK: it is left as is and the engine does not start (§5.3). */
class NewerStateSchema(val found: Int, val supported: Int) : Exception(
    "The local state has schema $found and this app supports $supported: install the current version",
)

/**
 * Rows are upserted by primary key. Text keys sort by their UTF-8 bytes (SQLite `BINARY`).
 */
interface StateTransaction {
    fun config(key: String): String?
    /** A null [value] removes the key. */
    fun putConfig(key: String, value: String?)

    fun jobs(): List<JobCopy>
    fun replaceJobs(jobs: List<JobCopy>)

    /** In `sourcePosition` order. */
    fun sourceStates(jobId: String): List<SourceState>
    fun putSourceState(state: SourceState)
    /** Removes the source and its index entries. */
    fun deleteSource(jobId: String, sourceName: String)

    fun indexEntry(jobId: String, sourceName: String, relativePath: String): IndexEntry?
    /** Ordered by path, starting after [afterPath]. */
    fun indexEntries(jobId: String, sourceName: String, afterPath: String?, limit: Int): List<IndexEntry>
    fun putIndexEntry(entry: IndexEntry)
    fun deleteIndexEntry(jobId: String, sourceName: String, relativePath: String)

    fun run(id: String): LocalRun?
    /** Every run of the Job, newest `startedAt` first. */
    fun runs(jobId: String): List<LocalRun>
    /** A page of [runs], in the same order. */
    fun runs(jobId: String, offset: Int, limit: Int): List<LocalRun>
    /** The newest `startedAt` among the runs of the Job, or among those not after [notAfter]; without reading them. */
    fun lastRunStart(jobId: String, notAfter: Instant? = null): Instant?
    /**
     * Retention (agente-pc.md §3.2), for every good answer of Jobs: finished runs lose their entries and batches,
     * each Job keeps its last [StateRetention.RUNS_PER_JOB] runs, and a Job absent from [listedJobIds] for
     * [StateRetention.AGE], and with no unfinished run, loses its sources, index, runs, plan and request.
     */
    fun prune(listedJobIds: Set<String>, now: Instant)
    /** Runs whose phase is not final, oldest first. */
    fun unfinishedRuns(): List<LocalRun>
    fun putRun(run: LocalRun)
    /** Removes the run with its batches, entries and issues. */
    fun deleteRun(id: String)

    fun runBatches(localRunId: String): List<LocalRunBatch>
    fun putRunBatch(batch: LocalRunBatch)

    /** Ordered by `seq`, starting after [afterSeq]. */
    fun runEntries(localRunId: String, afterSeq: Long?, limit: Int): List<LocalRunEntry>
    fun putRunEntry(entry: LocalRunEntry)

    fun runIssues(localRunId: String): List<LocalRunIssue>
    fun putRunIssue(issue: LocalRunIssue)
    fun deleteRunIssues(localRunId: String)

    /** Ordered by `seq`, starting after [afterSeq]. */
    fun pendingPlan(jobId: String, afterSeq: Long?, limit: Int): List<PendingPlanItem>
    fun putPendingPlanItem(item: PendingPlanItem)
    fun deletePendingPlan(jobId: String)

    fun runLease(): RunLease?
    fun putRunLease(lease: RunLease?)

    /** Oldest request first. */
    fun pendingUserRuns(): List<PendingUserRun>
    fun putPendingUserRun(run: PendingUserRun)
    fun deletePendingUserRun(jobId: String)

    fun alertState(kind: AlertKind, key: String): AlertState?
    fun putAlertState(state: AlertState)
    fun deleteAlertState(kind: AlertKind, key: String)

    fun updateState(key: String): String?
    fun putUpdateState(key: String, value: String?)

    fun statusNotes(): List<StatusNote>
    fun putStatusNote(note: StatusNote)
    fun deleteStatusNote(key: String)

    /** Removes everything of one Job: sources, index, runs, pending plan and pending user run. */
    fun deleteJobData(jobId: String)
    /** Removes what was backed up and how: Jobs, sources, index, runs, plan, requests and notices. Keeps the rest. */
    fun deleteBackupData()

    /** Empties every table but the lease: its run may be alive, and it frees itself otherwise. */
    fun deleteAll()
}

object StateRetention {
    const val RUNS_PER_JOB = 100
    val AGE: Duration = Duration.ofDays(30)
    /** `AgentConfig`: since when the server has not listed the Job. */
    const val ABSENT_SINCE = "jobAbsentSince:"
}
