package app.devicecloud.engine.platform.fakes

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

class InMemoryEngineStateStore : EngineStateStore {
    override suspend fun <T> transaction(block: StateTransaction.() -> T): T = Skeleton().block()

    private class Skeleton : StateTransaction {
        override fun config(key: String): String? = null
        override fun putConfig(key: String, value: String?) = Unit
        override fun jobs(): List<JobCopy> = emptyList()
        override fun replaceJobs(jobs: List<JobCopy>) = Unit
        override fun sourceStates(jobId: String): List<SourceState> = emptyList()
        override fun putSourceState(state: SourceState) = Unit
        override fun deleteSource(jobId: String, sourceName: String) = Unit
        override fun indexEntry(jobId: String, sourceName: String, relativePath: String): IndexEntry? = null
        override fun indexEntries(jobId: String, sourceName: String, afterPath: String?, limit: Int) =
            emptyList<IndexEntry>()
        override fun putIndexEntry(entry: IndexEntry) = Unit
        override fun deleteIndexEntry(jobId: String, sourceName: String, relativePath: String) = Unit
        override fun run(id: String): LocalRun? = null
        override fun runs(jobId: String): List<LocalRun> = emptyList()
        override fun unfinishedRuns(): List<LocalRun> = emptyList()
        override fun putRun(run: LocalRun) = Unit
        override fun deleteRun(id: String) = Unit
        override fun runBatches(localRunId: String): List<LocalRunBatch> = emptyList()
        override fun putRunBatch(batch: LocalRunBatch) = Unit
        override fun runEntries(localRunId: String, afterSeq: Long?, limit: Int) = emptyList<LocalRunEntry>()
        override fun putRunEntry(entry: LocalRunEntry) = Unit
        override fun runIssues(localRunId: String): List<LocalRunIssue> = emptyList()
        override fun putRunIssue(issue: LocalRunIssue) = Unit
        override fun pendingPlan(jobId: String): List<PendingPlanItem> = emptyList()
        override fun replacePendingPlan(jobId: String, items: List<PendingPlanItem>) = Unit
        override fun runLease(): RunLease? = null
        override fun putRunLease(lease: RunLease?) = Unit
        override fun pendingUserRuns(): List<PendingUserRun> = emptyList()
        override fun putPendingUserRun(run: PendingUserRun) = Unit
        override fun deletePendingUserRun(jobId: String) = Unit
        override fun alertState(kind: AlertKind, key: String): AlertState? = null
        override fun putAlertState(state: AlertState) = Unit
        override fun deleteAlertState(kind: AlertKind, key: String) = Unit
        override fun updateState(key: String): String? = null
        override fun putUpdateState(key: String, value: String?) = Unit
        override fun statusNotes(): List<StatusNote> = emptyList()
        override fun putStatusNote(note: StatusNote) = Unit
        override fun deleteStatusNote(key: String) = Unit
        override fun deleteJobData(jobId: String) = Unit
        override fun deleteAll() = Unit
    }
}
