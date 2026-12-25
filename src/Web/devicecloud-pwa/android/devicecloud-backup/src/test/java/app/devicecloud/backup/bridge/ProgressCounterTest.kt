package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.LocalRunEntry
import app.devicecloud.engine.platform.PlanItemKind
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.protocol.v1.FileEntryResults
import app.devicecloud.engine.protocol.v1.RunTrigger
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Test
import java.time.Instant
import java.util.concurrent.atomic.AtomicLong

/** The progress is followed by what is written, without going through the whole run every second. */
class ProgressCounterTest {
    private val real = CountingStore(InMemoryEngineStateStore())
    private val store = WatchedStateStore(real)
    private val sent = mutableMapOf<String, AtomicLong>()
    private val counter = ProgressCounter(store, "job", sent)

    @Test
    fun theEntriesAreReadOnceHoweverManyTimesTheProgressIsAskedFor() = runBlocking {
        open(RunPhase.Scanning, entry(1), entry(2))

        counter.progress()
        val first = real.pages
        repeat(5) { counter.progress() }

        assertEquals(first, real.pages)
    }

    @Test
    fun theCountersFollowWhatIsWrittenAfterwards() = runBlocking {
        open(RunPhase.Scanning, entry(1))
        assertEquals(RunProgress("job", RunPhase.Scanning, 1, null, 0, null), counter.progress())

        store.transaction { putRunEntry(entry(2)) }
        assertEquals(RunProgress("job", RunPhase.Scanning, 2, null, 0, null), counter.progress())

        store.transaction {
            putRun(run(RunPhase.Uploading))
            putRunEntry(entry(1, result = FileEntryResults.UPLOAD, uploadId = "a"))
            putRunEntry(entry(2, result = FileEntryResults.UPLOAD, uploadId = "b"))
        }
        assertEquals(uploading(files = 0, bytes = 0), counter.progress())

        sent["a"] = AtomicLong(4)
        assertEquals(uploading(files = 0, bytes = 4), counter.progress())

        store.transaction { putRunEntry(entry(1, result = "stored", uploadId = "a")) }
        assertEquals(uploading(files = 1, bytes = 10), counter.progress())
    }

    @Test
    fun whatARolledBackTransactionWroteIsNotCounted() = runBlocking {
        open(RunPhase.Scanning, entry(1))
        counter.progress()

        runCatching {
            store.transaction {
                putRunEntry(entry(2))
                error("rolled back")
            }
        }

        assertEquals(1L, counter.progress()?.filesDone)
    }

    @Test
    fun aNewRunOfTheJobStartsItsOwnCounters() = runBlocking {
        open(RunPhase.Scanning, entry(1), entry(2))
        counter.progress()

        store.transaction {
            deleteRun("run")
            putRun(run(RunPhase.Scanning, "next"))
            putRunEntry(entry(1, run = "next"))
        }

        assertEquals(1L, counter.progress()?.filesDone)
    }

    private fun uploading(files: Long, bytes: Long) = RunProgress("job", RunPhase.Uploading, files, 2, bytes, 20)

    private suspend fun open(phase: RunPhase, vararg entries: LocalRunEntry) = store.transaction {
        putRun(run(phase))
        entries.forEach { putRunEntry(it) }
    }

    private fun run(phase: RunPhase, id: String = "run") =
        LocalRun(id, "job", 1, null, RunTrigger.SCHEDULED.wire, RunKind.Normal, phase, "scan", Instant.EPOCH, null, null, null)

    private fun entry(seq: Long, run: String = "run", result: String? = null, uploadId: String? = null) =
        LocalRunEntry(run, seq, "v", "f$seq", PlanItemKind.File, 10, null, null, null, result, uploadId, null, 0)

    private class CountingStore(private val real: EngineStateStore) : EngineStateStore {
        var pages = 0

        override suspend fun <T> transaction(block: StateTransaction.() -> T): T = real.transaction {
            val reads = this
            object : StateTransaction by reads {
                override fun runEntries(localRunId: String, afterSeq: Long?, limit: Int): List<LocalRunEntry> {
                    pages++
                    return reads.runEntries(localRunId, afterSeq, limit)
                }
            }.block()
        }
    }
}
