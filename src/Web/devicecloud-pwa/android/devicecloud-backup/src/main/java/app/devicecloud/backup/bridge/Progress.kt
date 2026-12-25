package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.LocalRunEntry
import app.devicecloud.engine.platform.PlanItemKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.protocol.v1.FileEntryResults
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicLong

/** Tells the listeners what each transaction wrote of the entries of the runs, once it is committed. */
internal class WatchedStateStore(private val real: EngineStateStore) : EngineStateStore {
    private val listeners = CopyOnWriteArrayList<(LocalRunEntry) -> Unit>()

    fun watch(listener: (LocalRunEntry) -> Unit): AutoCloseable {
        listeners += listener
        return AutoCloseable { listeners -= listener }
    }

    override suspend fun <T> transaction(block: StateTransaction.() -> T): T = real.transaction(block)
}

/** The progress of the open run of a Job; [sent] has the bytes read so far of each upload. */
internal class ProgressCounter(
    private val store: WatchedStateStore,
    private val jobId: String,
    private val sent: Map<String, AtomicLong>,
) : AutoCloseable {
    suspend fun progress(): RunProgress? = store.transaction { progressOf(jobId) }

    /** From the entries of the open run; totals are not known until it uploads. */
    private fun StateTransaction.progressOf(jobId: String): RunProgress? {
        val run = unfinishedRuns().firstOrNull { it.jobId == jobId } ?: return null
        val uploading = run.phase == RunPhase.Uploading || run.phase == RunPhase.Completing
        var files = 0L
        var filesDone = 0L
        var bytes = 0L
        var bytesDone = 0L
        var after: Long? = null
        do {
            val page = runEntries(run.id, after, PAGE)
            for (entry in page) {
                if (entry.kind != PlanItemKind.File || (uploading && entry.uploadId == null)) continue
                val size = entry.size ?: 0
                files++
                bytes += size
                if (entry.result != FileEntryResults.UPLOAD) {
                    filesDone++
                    bytesDone += size
                } else {
                    bytesDone += minOf(sent[entry.uploadId]?.get() ?: 0, size)
                }
            }
            after = page.lastOrNull()?.seq
        } while (page.size >= PAGE)
        return if (uploading) {
            RunProgress(jobId, run.phase, filesDone, files, bytesDone, bytes)
        } else {
            RunProgress(jobId, run.phase, files, null, 0, null)
        }
    }

    override fun close() = Unit
}

private const val PAGE = 500
