package app.devicecloud.engine.platform.contract

import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.platform.AccessState
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.AlertState
import app.devicecloud.engine.platform.BaselineState
import app.devicecloud.engine.platform.BatchState
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.IndexEntry
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.JobCopy
import app.devicecloud.engine.platform.LastProbe
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.LocalRunBatch
import app.devicecloud.engine.platform.LocalRunEntry
import app.devicecloud.engine.platform.LocalRunIssue
import app.devicecloud.engine.platform.PendingPlanItem
import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.PlanItemKind
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunLease
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.Severity
import app.devicecloud.engine.platform.SourceState
import app.devicecloud.engine.platform.SourceStateKind
import app.devicecloud.engine.platform.StateRetention
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import java.time.Duration
import java.time.Instant
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.sync.Mutex
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Before
import org.junit.Test

abstract class EngineStateStoreHarness {
    /**
     * A new store over the same data, as after a restart of the process. Earlier ones stay usable
     * where the adapter allows it, to compete with the new one.
     */
    abstract fun newStore(): EngineStateStore
}

abstract class EngineStateStoreContract {
    protected abstract fun newHarness(): EngineStateStoreHarness

    private lateinit var harness: EngineStateStoreHarness
    private lateinit var store: EngineStateStore
    private val at = Instant.parse("2026-06-07T08:09:10.123Z")

    @Before
    fun createStore() {
        harness = newHarness()
        store = harness.newStore()
    }

    private fun <T> tx(block: StateTransaction.() -> T): T = runBlocking { store.transaction(block) }

    private fun job(id: String, revision: Long = 1) = JobCopy(id, revision, true, "{\"id\":\"$id\"}", at)

    private fun sourceState(jobId: String, position: Int, name: String) = SourceState(
        jobId = jobId,
        sourcePosition = position,
        sourceName = name,
        clientPath = "content://media/external/file",
        kind = SourceStateKind.MediaStore,
        deviceRootNodeId = "node-$name",
        rootIdentity = RootIdentity(null, mapOf("external_primary" to "v1", "1a2b-3c4d" to "v2")),
        baseline = BaselineState.Established,
        accessState = AccessState.Partial,
        lastScanAt = at,
        lastScanComplete = true,
        lastFullVerifyAt = null,
        fullVerifyRequired = false,
        lastProbe = LastProbe.Ok,
        indexGeneration = 3,
        indexIdentity = RootIdentity("primary:7", mapOf("external" to "v1")),
    )

    private fun anEntry(jobId: String, source: String, path: String) = IndexEntry(
        jobId, source, path, 10, at, "ab".repeat(32), IndexState.Confirmed, null, "scan-1", at, null,
    )

    private fun run(id: String, jobId: String, startedAt: Instant, phase: RunPhase) = LocalRun(
        id, jobId, 4, null, "Schedule", RunKind.Normal, phase, "scan-1", startedAt, null, null, null,
    )

    private fun runEntry(runId: String, seq: Long) = LocalRunEntry(
        runId, seq, "docs", "f$seq", PlanItemKind.File, 1, at, null, null, null, null, null, 0,
    )

    @Test
    fun committedRowsSurviveARestart() {
        tx {
            putConfig("deviceId", "d-1")
            replaceJobs(listOf(job("j1")))
            putSourceState(sourceState("j1", 0, "photos"))
        }
        store = harness.newStore()

        assertEquals("d-1", tx { config("deviceId") })
        assertEquals(listOf(job("j1")), tx { jobs() })
        assertEquals(listOf(sourceState("j1", 0, "photos")), tx { sourceStates("j1") })
    }

    @Test
    fun failedTransactionChangesNothing() {
        tx {
            putConfig("deviceId", "d-1")
            putIndexEntry(anEntry("j1", "docs", "a"))
        }

        val failure = runCatching {
            tx {
                putConfig("deviceId", "d-2")
                deleteIndexEntry("j1", "docs", "a")
                replaceJobs(listOf(job("j1")))
                check(false) { "boom" }
            }
        }.exceptionOrNull()

        assertEquals("boom", failure?.message)
        assertEquals("d-1", tx { config("deviceId") })
        assertEquals(anEntry("j1", "docs", "a"), tx { indexEntry("j1", "docs", "a") })
        assertEquals(emptyList<JobCopy>(), tx { jobs() })
    }

    @Test
    fun concurrentTransactionsDoNotLoseWrites() {
        runBlocking {
            repeat(50) {
                launch(Dispatchers.Default) {
                    store.transaction { putConfig("n", ((config("n")?.toInt() ?: 0) + 1).toString()) }
                }
            }
        }

        assertEquals("50", tx { config("n") })
    }

    @Test
    fun nullRemovesConfigAndUpdateState() {
        tx {
            putConfig("k", "v")
            putUpdateState("k", "v")
        }
        assertEquals("v", tx { updateState("k") })
        tx {
            putConfig("k", null)
            putUpdateState("k", null)
        }

        assertNull(tx { config("k") })
        assertNull(tx { updateState("k") })
    }

    @Test
    fun replaceJobsDropsTheOthers() {
        tx { replaceJobs(listOf(job("j1"), job("j2"))) }
        tx { replaceJobs(listOf(job("j2", 7))) }

        assertEquals(listOf(job("j2", 7)), tx { jobs() })
    }

    @Test
    fun sourceStatesAreUpsertedAndOrderedByPosition() {
        tx {
            putSourceState(sourceState("j1", 1, "b"))
            putSourceState(sourceState("j1", 0, "z"))
            putSourceState(sourceState("j1", 1, "b").copy(indexGeneration = 9))
        }

        assertEquals(listOf("z", "b"), tx { sourceStates("j1").map { it.sourceName } })
        assertEquals(9L, tx { sourceStates("j1").last().indexGeneration })
    }

    @Test
    fun indexIsPagedInUtf8OrderWithExactPaths() {
        // Both forms of an accented letter are different paths.
        // U+FF61 sorts before U+1F600 in UTF-8 (and after it in UTF-16).
        val paths = listOf("B", "a", "e\u0301", "\u00e9", "｡", "\uD83D\uDE00")
        tx { paths.shuffled().forEach { putIndexEntry(anEntry("j1", "docs", it)) } }

        val expected = listOf("B", "a", "e\u0301", "\u00e9", "｡", "\uD83D\uDE00")
        val firstPage = tx { indexEntries("j1", "docs", null, 3) }.map { it.relativePath }
        val rest = tx { indexEntries("j1", "docs", firstPage.last(), 10) }.map { it.relativePath }

        assertEquals(expected, firstPage + rest)
    }

    @Test
    fun deleteSourceRemovesItsIndexOnly() {
        tx {
            putSourceState(sourceState("j1", 0, "a"))
            putSourceState(sourceState("j1", 1, "b"))
            putIndexEntry(anEntry("j1", "a", "x"))
            putIndexEntry(anEntry("j1", "b", "x"))
        }
        tx { deleteSource("j1", "a") }

        assertEquals(listOf("b"), tx { sourceStates("j1").map { it.sourceName } })
        assertNull(tx { indexEntry("j1", "a", "x") })
        assertEquals(anEntry("j1", "b", "x"), tx { indexEntry("j1", "b", "x") })
    }

    @Test
    fun runsAreListedByDateAndUnfinishedOnesApart() {
        tx {
            putRun(run("r1", "j1", at, RunPhase.Done))
            putRun(run("r2", "j1", at.plusSeconds(10), RunPhase.Uploading))
            putRun(run("r3", "j2", at.plusSeconds(5), RunPhase.Scanning))
        }

        assertEquals(listOf("r2", "r1"), tx { runs("j1").map { it.id } })
        assertEquals(listOf("r3", "r2"), tx { unfinishedRuns().map { it.id } })
        assertEquals(run("r1", "j1", at, RunPhase.Done), tx { run("r1") })
    }

    @Test
    fun runDetailsAreOrderedPagedAndRemovedWithTheRun() {
        tx {
            putRun(run("r1", "j1", at, RunPhase.Uploading))
            putRunBatch(LocalRunBatch("r1", 2, "b2", 1, 0, BatchState.Pending))
            putRunBatch(LocalRunBatch("r1", 1, "b1", 1, 0, BatchState.Pending))
            putRunBatch(LocalRunBatch("r1", 1, "b1", 1, 0, BatchState.Accepted))
            listOf(3L, 1L, 2L).forEach { putRunEntry(runEntry("r1", it)) }
            putRunIssue(LocalRunIssue("r1", 1, "docs", null, "client_unreadable"))
        }

        assertEquals(listOf("b1", "b2"), tx { runBatches("r1").map { it.batchId } })
        assertEquals(BatchState.Accepted, tx { runBatches("r1").first().state })
        assertEquals(listOf(1L, 2L), tx { runEntries("r1", null, 2).map { it.seq } })
        assertEquals(listOf(runEntry("r1", 3)), tx { runEntries("r1", 2, 2) })
        assertEquals(1, tx { runIssues("r1").size })

        tx { deleteRun("r1") }

        assertNull(tx { run("r1") })
        assertEquals(emptyList<LocalRunBatch>(), tx { runBatches("r1") })
        assertEquals(emptyList<LocalRunEntry>(), tx { runEntries("r1", null, 10) })
        assertEquals(emptyList<LocalRunIssue>(), tx { runIssues("r1") })
    }

    @Test
    fun pendingPlanIsPagedAndClearedPerJob() {
        fun item(jobId: String, seq: Long) =
            PendingPlanItem(jobId, seq, "docs", "f$seq", PlanItemKind.Deletion, null, null, null)
        tx {
            listOf(3L, 1L, 2L).forEach { putPendingPlanItem(item("j1", it)) }
            putPendingPlanItem(item("j2", 1))
        }
        assertEquals(listOf(1L, 2L), tx { pendingPlan("j1", null, 2).map { it.seq } })
        assertEquals(listOf(item("j1", 3)), tx { pendingPlan("j1", 2, 2) })

        tx { deletePendingPlan("j1") }

        assertEquals(emptyList<PendingPlanItem>(), tx { pendingPlan("j1", null, 10) })
        assertEquals(listOf(item("j2", 1)), tx { pendingPlan("j2", null, 10) })
    }

    @Test
    fun instantsKeepTheirPrecisionAndOrder() {
        val instants = listOf(
            Instant.parse("1601-01-01T00:00:00Z"),
            Instant.parse("2026-06-07T08:09:10Z"),
            Instant.parse("2026-06-07T08:09:10.000000001Z"),
            Instant.parse("3000-01-01T00:00:00.5Z"),
        )
        tx {
            instants.forEachIndexed { i, start -> putRun(run("r$i", "j1", start, RunPhase.Done)) }
            putIndexEntry(anEntry("j1", "docs", "a").copy(mtimeUtc = instants[2], changeSeenAtUtc = instants[0]))
        }

        assertEquals(instants.reversed(), tx { runs("j1").map { it.startedAt } })
        assertEquals(instants[2], tx { indexEntry("j1", "docs", "a") }?.mtimeUtc)
        assertEquals(instants[0], tx { indexEntry("j1", "docs", "a") }?.changeSeenAtUtc)
    }

    @Test
    fun leaseIsASingleRow() {
        assertNull(tx { runLease() })
        val lease = RunLease("o1", "boot-1", LeaseKind.Worker, at, at, Duration.ofSeconds(90))
        tx { putRunLease(lease) }
        tx { putRunLease(lease.copy(ownerId = "o2")) }
        assertEquals(lease.copy(ownerId = "o2"), tx { runLease() })

        tx { putRunLease(null) }

        assertNull(tx { runLease() })
    }

    @Test
    fun aPlanItemKeepsTheSourceTimeAndTheSeenChange() {
        val source = java.time.Instant.parse("2026-01-02T03:04:05.006Z")
        val seen = java.time.Instant.parse("2026-02-02T03:04:05.006Z")
        val item = PendingPlanItem("j1", 1, "docs", "a", PlanItemKind.File, 1, seen, null, source, seen)
        val entry = LocalRunEntry("r1", 1, "docs", "a", PlanItemKind.File, 1, seen, null, null, null, null, null, 0, source, seen)
        tx {
            putPendingPlanItem(item)
            putRunEntry(entry)
        }
        assertEquals(listOf(item), tx { pendingPlan("j1", null, 10) })
        assertEquals(listOf(entry), tx { runEntries("r1", null, 10) })
    }

    @Test
    fun aPendingPlanAddedInChunksIsReadBackInPages() {
        (1L..1200L).chunked(500).forEach { chunk ->
            tx {
                chunk.forEach {
                    putPendingPlanItem(PendingPlanItem("j1", it, "docs", "f$it", PlanItemKind.File, it, null, null))
                }
            }
        }

        val pages = generateSequence(tx { pendingPlan("j1", null, 500) }) { page ->
            page.lastOrNull()?.let { last -> tx { pendingPlan("j1", last.seq, 500) } }
        }.takeWhile { it.isNotEmpty() }.toList()

        assertEquals(listOf(500, 500, 200), pages.map { it.size })
        assertEquals((1L..1200L).toList(), pages.flatten().map { it.seq })
    }

    @Test
    fun twoStoresCompetingForTheRunLeaseGiveItToOne() {
        val stores = listOf(store, harness.newStore())
        val clock = FakeEngineClock()

        val permits = runBlocking {
            (0 until 20).map { i ->
                async(Dispatchers.Default) {
                    RunGate(stores[i % 2], clock, "boot", mutex = Mutex()).tryAcquire(LeaseKind.Worker, "job$i")
                }
            }.awaitAll()
        }

        assertEquals(1, permits.count { it != null })
        assertEquals(20, runBlocking { stores[1].transaction { pendingUserRuns() } }.size)
        assertEquals(permits.firstNotNullOf { it }.ownerId, tx { runLease() }?.ownerId)
    }

    @Test
    fun userRunsAlertsAndNotesAreKeptByKey() {
        val alert = AlertState(AlertKind.RunFailed, "j1", at)
        val note = StatusNote("battery", Severity.Warning, "{}", at)
        tx {
            putPendingUserRun(PendingUserRun("j2", at.plusSeconds(1)))
            putPendingUserRun(PendingUserRun("j1", at))
            putPendingUserRun(PendingUserRun("j2", at.plusSeconds(2)))
            putAlertState(alert)
            putStatusNote(note)
        }

        assertEquals(listOf("j1", "j2"), tx { pendingUserRuns().map { it.jobId } })
        assertEquals(alert, tx { alertState(AlertKind.RunFailed, "j1") })
        assertNull(tx { alertState(AlertKind.RelinkRequired, "j1") })
        assertEquals(listOf(note), tx { statusNotes() })

        tx {
            deletePendingUserRun("j1")
            deleteAlertState(AlertKind.RunFailed, "j1")
            deleteStatusNote("battery")
        }

        assertEquals(listOf("j2"), tx { pendingUserRuns().map { it.jobId } })
        assertNull(tx { alertState(AlertKind.RunFailed, "j1") })
        assertEquals(emptyList<StatusNote>(), tx { statusNotes() })
    }

    @Test
    fun deleteJobDataLeavesTheOtherJobs() {
        tx {
            listOf("j1", "j2").forEach { job ->
                putSourceState(sourceState(job, 0, "a"))
                putIndexEntry(anEntry(job, "a", "x"))
                putRun(run("run-$job", job, at, RunPhase.Done))
                putRunEntry(runEntry("run-$job", 1))
                putPendingPlanItem(PendingPlanItem(job, 1, "a", "x", PlanItemKind.File, 1, at, null))
                putPendingUserRun(PendingUserRun(job, at))
            }
        }
        tx { deleteJobData("j1") }

        assertEquals(emptyList<SourceState>(), tx { sourceStates("j1") })
        assertNull(tx { indexEntry("j1", "a", "x") })
        assertEquals(emptyList<LocalRun>(), tx { runs("j1") })
        assertEquals(emptyList<LocalRunEntry>(), tx { runEntries("run-j1", null, 10) })
        assertEquals(emptyList<PendingPlanItem>(), tx { pendingPlan("j1", null, 10) })
        assertEquals(listOf("j2"), tx { pendingUserRuns().map { it.jobId } })
        assertEquals(1, tx { sourceStates("j2").size })
        assertEquals(1, tx { runEntries("run-j2", null, 10).size })
    }

    @Test
    fun deleteBackupDataKeepsTheSettingsTheUpdateStateAndTheLease() {
        val lease = RunLease("o1", "b", LeaseKind.Foreground, at, at, Duration.ZERO)
        tx {
            putConfig("indexGeneration", "g-1")
            replaceJobs(listOf(job("j1")))
            putIndexEntry(anEntry("j1", "a", "x"))
            putStatusNote(StatusNote("note", Severity.Error, "{}", at))
            putRunLease(lease)
            putConfig(StateRetention.ABSENT_SINCE + "j2", at.toString())
        }
        tx { deleteBackupData() }

        // What says since when a Job of that account was not listed goes with it.
        assertNull(tx { config(StateRetention.ABSENT_SINCE + "j2") })
        assertEquals("g-1", tx { config("indexGeneration") })
        assertEquals(emptyList<JobCopy>(), tx { jobs() })
        assertNull(tx { indexEntry("j1", "a", "x") })
        assertEquals(emptyList<StatusNote>(), tx { statusNotes() })
        assertEquals(lease, tx { runLease() })
    }

    @Test
    fun deleteAllEmptiesTheStoreButTheLeaseOfARunThatMayBeAlive() {
        tx {
            putConfig("deviceId", "d-1")
            replaceJobs(listOf(job("j1")))
            putIndexEntry(anEntry("j1", "a", "x"))
            putRunLease(RunLease("o1", "b", LeaseKind.Foreground, at, at, Duration.ZERO))
        }
        tx { deleteAll() }

        assertNull(tx { config("deviceId") })
        assertEquals(emptyList<JobCopy>(), tx { jobs() })
        assertNull(tx { indexEntry("j1", "a", "x") })
        assertEquals("o1", tx { runLease() }?.ownerId)
    }

    private fun savedJobState(phase: RunPhase) = tx {
        putSourceState(sourceState("j1", 0, "photos"))
        putIndexEntry(anEntry("j1", "photos", "a"))
        putRun(run("r1", "j1", at, phase))
        putPendingPlanItem(PendingPlanItem("j1", 1, "photos", "f1", PlanItemKind.Deletion, null, null, null))
        putPendingUserRun(PendingUserRun("j1", at))
    }

    /** Sources, index entries, runs, plan items and requests of `j1`. */
    private fun jobState() = tx {
        listOf(
            sourceStates("j1").size,
            indexEntries("j1", "photos", null, 10).size,
            runs("j1").size,
            pendingPlan("j1", null, 10).size,
            pendingUserRuns().size,
        )
    }

    private fun days(count: Long) = at + Duration.ofDays(count)

    @Test
    fun finishedRunsLoseTheirEntriesAndBatches() {
        tx {
            for ((id, phase) in listOf("done" to RunPhase.Done, "open" to RunPhase.Uploading)) {
                putRun(run(id, "j1", at, phase))
                putRunBatch(LocalRunBatch(id, 1, "b", 1, 0, BatchState.Accepted))
                putRunEntry(runEntry(id, 1))
                putRunIssue(LocalRunIssue(id, 1, "docs", null, "client_unreadable"))
            }
        }

        tx { prune(setOf("j1"), at) }

        assertEquals(0 to 0, tx { runEntries("done", null, 10).size to runBatches("done").size })
        assertEquals("done", tx { run("done") }?.id)
        assertEquals(1, tx { runIssues("done").size })
        assertEquals(1 to 1, tx { runEntries("open", null, 10).size to runBatches("open").size })
    }

    @Test
    fun eachJobKeepsItsLastHundredRuns() {
        fun id(n: Int) = "r%03d".format(n)
        tx {
            for (n in 0 until 103) {
                // The oldest is still unfinished.
                val phase = if (n == 0) RunPhase.Uploading else RunPhase.Done
                putRun(run(id(n), "j1", at.plusSeconds(n * 3600L), phase))
            }
            putRun(run("lone", "j2", at, RunPhase.Failed))
            putRunIssue(LocalRunIssue(id(1), 1, "docs", null, "client_unreadable"))
        }

        tx { prune(setOf("j1", "j2"), at) }

        assertEquals(listOf(0) + (3..102), tx { (0 until 103).filter { run(id(it)) != null } })
        assertEquals(emptyList<LocalRunIssue>(), tx { runIssues(id(1)) })
        assertEquals("lone", tx { run("lone") }?.id)
    }

    @Test
    fun aJobLosesItsStateAfterThirtyDaysWithoutBeingListed() {
        savedJobState(RunPhase.Done)
        val whole = listOf(1, 1, 1, 1, 1)

        tx { prune(emptySet(), at) }
        tx { prune(emptySet(), days(29)) }
        assertEquals(whole, jobState())

        // Listed again: the count starts over.
        tx { prune(setOf("j1"), days(29)) }
        tx { prune(emptySet(), days(31)) }
        tx { prune(emptySet(), days(60)) }
        assertEquals(whole, jobState())

        tx { prune(emptySet(), days(61)) }
        assertEquals(listOf(0, 0, 0, 0, 0), jobState())
        assertNull(tx { config(StateRetention.ABSENT_SINCE + "j1") })
    }

    // No answer of Jobs will ever close it: after the same thirty days it goes with the rest.
    @Test
    fun aRunLeftUnfinishedOfADeletedJobDoesNotKeepItsStateForEver() {
        savedJobState(RunPhase.Uploading)

        tx { prune(emptySet(), at) }
        tx { prune(emptySet(), days(29)) }
        assertEquals(listOf(1, 1, 1, 1, 1), jobState())

        tx { prune(emptySet(), days(30)) }
        assertEquals(listOf(0, 0, 0, 0, 0), jobState())
        assertNull(tx { config(StateRetention.ABSENT_SINCE + "j1") })
    }

    @Test
    fun runsAreReadByPagesAndTheirLastStartWithoutReadingThem() {
        tx { (1..3).forEach { putRun(run("r$it", "j1", at.plusSeconds(it.toLong()), RunPhase.Done)) } }

        assertEquals(listOf("r3", "r2"), tx { runs("j1", 0, 2).map { it.id } })
        assertEquals(listOf("r1"), tx { runs("j1", 2, 2).map { it.id } })
        assertEquals(at.plusSeconds(3), tx { lastRunStart("j1") })
        assertEquals(at.plusSeconds(2), tx { lastRunStart("j1", at.plusSeconds(2)) })
        assertNull(tx { lastRunStart("j1", at) })
        assertNull(tx { lastRunStart("other") })
    }
}
