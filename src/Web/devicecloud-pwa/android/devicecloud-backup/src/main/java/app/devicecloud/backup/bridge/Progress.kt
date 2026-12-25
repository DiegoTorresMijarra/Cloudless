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

    override suspend fun <T> transaction(block: StateTransaction.() -> T): T {
        if (listeners.isEmpty()) return real.transaction(block)
        val written = mutableListOf<LocalRunEntry>()
        val result = real.transaction {
            val inner = this
            written.clear()
            object : StateTransaction by inner {
                override fun putRunEntry(entry: LocalRunEntry) {
                    inner.putRunEntry(entry)
                    written += entry
                }
            }.block()
        }
        for (entry in written) listeners.forEach { it(entry) }
        return result
    }
}

/**
 * The progress of the open run of a Job, with [sent] holding the bytes read so far of each upload. The entries are
 * read once; from then on the counters follow what is written. Totals are not known until the run uploads.
 */
internal class ProgressCounter(
    private val store: WatchedStateStore,
    private val jobId: String,
    private val sent: Map<String, AtomicLong>,
) : AutoCloseable {
    private class Counted(val size: Long, val uploadId: String?, val done: Boolean)

    private class Totals {
        var files = 0L
        var filesDone = 0L
        var bytes = 0L
        var bytesDone = 0L

        fun add(entry: Counted, sign: Int) {
            files += sign
            bytes += sign * entry.size
            if (entry.done) {
                filesDone += sign
                bytesDone += sign * entry.size
            }
        }
    }

    // Guarded by `this`: the writes come from the threads of the uploads.
    private var runId: String? = null
    private val entries = HashMap<Long, Counted>()
    private val all = Totals()

    /** The files that have an upload: what the run counts once it uploads. */
    private val uploads = Totals()

    /** The uploads still to finish, and the size of each. */
    private val pending = HashMap<String, Long>()

    private val watch = store.watch { entry -> synchronized(this) { if (entry.localRunId == runId) count(entry) } }

    suspend fun progress(): RunProgress? {
        val (run, unread) = store.transaction {
            val run = unfinishedRuns().firstOrNull { it.jobId == jobId }
            run to (run != null && run.id != synchronized(this@ProgressCounter) { runId })
        }
        if (run == null) return null
        if (unread) read(run.id)
        val uploading = run.phase == RunPhase.Uploading || run.phase == RunPhase.Completing
        return synchronized(this) {
            if (!uploading) return RunProgress(jobId, run.phase, all.files, null, 0, null)
            var partial = 0L
            for ((uploadId, count) in sent) pending[uploadId]?.let { partial += minOf(count.get(), it) }
            RunProgress(jobId, run.phase, uploads.filesDone, uploads.files, uploads.bytesDone + partial, uploads.bytes)
        }
    }

    private suspend fun read(id: String) {
        synchronized(this) {
            runId = id
            entries.clear()
            pending.clear()
            for (totals in listOf(all, uploads)) {
                totals.files = 0
                totals.filesDone = 0
                totals.bytes = 0
                totals.bytesDone = 0
            }
        }
        var after: Long? = null
        do {
            val page = store.transaction { runEntries(id, after, PAGE) }
            synchronized(this) {
                // What has been written meanwhile is newer than what was read.
                page.forEach { if (it.seq !in entries) count(it) }
            }
            after = page.lastOrNull()?.seq
        } while (page.size >= PAGE)
    }

    private fun count(entry: LocalRunEntry) {
        if (entry.kind != PlanItemKind.File) return
        val now = Counted(entry.size ?: 0, entry.uploadId, entry.result != FileEntryResults.UPLOAD)
        entries.put(entry.seq, now)?.let { before ->
            all.add(before, -1)
            if (before.uploadId != null) {
                uploads.add(before, -1)
                pending.remove(before.uploadId)
            }
        }
        all.add(now, 1)
        if (now.uploadId != null) {
            uploads.add(now, 1)
            if (!now.done) pending[now.uploadId] = now.size
        }
    }

    override fun close() = watch.close()
}

private const val PAGE = 500
