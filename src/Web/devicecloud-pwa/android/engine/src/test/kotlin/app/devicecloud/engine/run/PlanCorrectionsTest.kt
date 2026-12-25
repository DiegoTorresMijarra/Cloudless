package app.devicecloud.engine.run

import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.BaselineState
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.JobCopy
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.platform.fakes.InMemoryMediaStoreReader
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.ClientIssueCodes
import app.devicecloud.engine.protocol.v1.ClosePlanRequest
import app.devicecloud.engine.protocol.v1.DeletionEntryResults
import app.devicecloud.engine.protocol.v1.FileEntryResults
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.RunState
import app.devicecloud.engine.scan.sha
import java.io.IOException
import java.time.Duration
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.sync.Mutex
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PlanCorrectionsTest {
    private val world = PlanWorld()
    private val server = world.server
    private val scan = world.scan

    private fun ready(outcome: PlanOutcome = world.plan()) =
        assertTrue("$outcome", outcome is PlanOutcome.ReadyToUpload)

    private fun sent() = server.received.flatMap { it.entries }
    private fun paths() = sent().map { it.path }.sorted()
    private fun state() = world.read { sourceStates(world.job.id) }.single()
    private fun StateTransaction.rows() = runEntries(runs(world.job.id).first().id, -1, 1000)
    private fun issues() = world.read { runIssues(runs(world.job.id).first().id) }.map { it.relativePath to it.code }

    private fun backedUp(vararg names: String) {
        world.write(*names)
        server.result = { FileEntryResults.UNCHANGED }
        ready()
        world.complete()
        scan.clock.advance(Duration.ofDays(1))
        server.received.clear()
        scan.reader.opened.clear()
    }

    /** Runs slices, each stopped while the second file it opens is read, until one is not. */
    private fun inSlices(between: () -> Unit = {}): Int {
        var opens = 0
        scan.reader.onOpen = { _, handle ->
            if (++opens == 2) scan.stop.stop(StopReason.SystemStopped)
            handle
        }
        repeat(8) { slice ->
            opens = 0
            scan.stop = StopController()
            val outcome = world.plan()
            if (outcome != PlanOutcome.Stopped) {
                ready(outcome)
                return slice + 1
            }
            scan.clock.advance(Duration.ofHours(7))
            between()
        }
        throw AssertionError("The plan never ended: ${scan.reader.opened}")
    }

    // 1
    @Test
    fun aFirstCopyCutDuringTheScanGoesOnWithTheHashesItHas() {
        val names = (1..6).map { "f$it" }
        world.write(*names.toTypedArray())

        val slices = inSlices()

        assertTrue("$slices", slices > 1)
        assertEquals(names, paths())
        assertTrue("${scan.reader.opened}", scan.reader.opened.size <= names.size + slices)
        assertEquals(1, world.runs().size)
    }

    // 1
    @Test
    fun theHashesSurviveTheServerAbandoningTheRun() {
        val names = (1..6).map { "f$it" }
        world.write(*names.toTypedArray())

        val slices = inSlices { server.run = null }

        assertEquals(names, paths())
        assertTrue("${scan.reader.opened}", scan.reader.opened.size <= names.size + slices)
        assertEquals("run-$slices", world.runs().single().serverRunId)
        assertEquals(ClosePlanRequest(1, 6, 0), server.closes.single())
    }

    // 1
    @Test
    fun aFileChangedBetweenSlicesIsReadAgain() {
        world.write("a", "b", "c")
        var changed = false

        inSlices {
            if (!changed) scan.write("a", "new content", scan.t0.plusSeconds(5))
            changed = true
        }

        assertEquals("sha256:" + sha("new content".toByteArray()), sent().single { it.path == "a" }.sha256.toString())
    }

    private fun replaceRoot() {
        scan.files.delete("primary", "Docs")
        scan.files.mkdirs("primary", "Docs")
    }

    // 2
    @Test
    fun anotherRootFolderIsNotPrefilteredByTheIndexOfTheOldOne() {
        world.write("a")
        scan.write("a", "aaaa")
        server.result = { FileEntryResults.UNCHANGED }
        ready()
        world.complete()
        scan.clock.advance(Duration.ofDays(1))
        server.received.clear()
        replaceRoot()
        scan.write("a", "bbbb")

        ready()

        assertEquals(listOf("sha256:" + sha("bbbb".toByteArray())), sent().map { it.sha256.toString() })
    }

    // 2
    @Test
    fun aReplacedRootIsNoticedAlsoWhenTheSourceNeverHadABaseline() {
        world.write("a", "sub/x")
        scan.write("a", "aaaa")
        scan.files.failListing("primary", "Docs/sub")
        server.result = { FileEntryResults.UNCHANGED }
        ready()
        world.complete()
        assertEquals(BaselineState.None, state().baseline)
        scan.clock.advance(Duration.ofDays(1))
        server.received.clear()
        replaceRoot()
        scan.write("a", "bbbb")

        ready()

        assertEquals(listOf("sha256:" + sha("bbbb".toByteArray())), sent().map { it.sha256.toString() })
    }

    // 2
    @Test
    fun aReplacedRootIsNoticedAlsoWhenTheDeviceGetsAnotherRootNode() {
        world.write("a")
        scan.write("a", "aaaa")
        server.result = { FileEntryResults.UNCHANGED }
        ready()
        world.complete()
        scan.clock.advance(Duration.ofDays(1))
        server.received.clear()
        replaceRoot()
        scan.write("a", "bbbb")
        world.job = world.job.copy(deviceRootNodeId = "node-2")

        ready()

        assertEquals(listOf("sha256:" + sha("bbbb".toByteArray())), sent().map { it.sha256.toString() })
    }

    // 3
    @Test
    fun aRenamedSourceDoesNotKeepAsConfirmedWhatItCouldNotSendUnderTheNewName() {
        backedUp("a", "b")
        world.job = world.job.copy(sources = listOf(world.source.copy(name = "papers")))
        scan.write("b", "other", scan.t0.plusSeconds(9))
        scan.files.failContent("primary", "Docs/b")

        ready()

        assertEquals(listOf("a"), paths())
        assertTrue("${scan.reader.opened}", "a" !in scan.reader.opened)
        assertEquals(IndexState.Pending, world.read { indexEntry(world.job.id, "papers", "b") }!!.state)
    }

    // 4
    @Test
    fun aNewRootNodeOfTheDeviceSendsEverythingWithoutReadingItAgain() {
        backedUp("a", "b")
        world.job = world.job.copy(deviceRootNodeId = "node-2")

        ready()

        assertEquals(listOf("a", "b"), paths())
        assertEquals(emptyList<String>(), scan.reader.opened)
        assertEquals("node-2", state().deviceRootNodeId)
    }

    // 4
    @Test
    fun aNewRootNodeLeavesWhatCannotBeListedAsPending() {
        backedUp("a", "sub/x")
        world.job = world.job.copy(deviceRootNodeId = "node-2")
        scan.files.failListing("primary", "Docs/sub")

        ready()

        assertEquals(IndexState.Pending, world.read { indexEntry(world.job.id, "docs", "sub/x") }!!.state)
    }

    // 5
    @Test
    fun aFolderThatNeverCanBeReadDoesNotKeepTheReconciliationDue() {
        world.write("a", "sub/x")
        scan.files.failListing("primary", "Docs/sub")

        ready()

        assertEquals(false, state().fullVerifyRequired)
        assertEquals(scan.clock.wallNow(), state().lastFullVerifyAt)
    }

    // 5
    @Test
    fun anEmptiedMediaStoreVolumeDoesNotKeepTheReconciliationDue() {
        scan.files.unmount("primary")
        scan.files.mount(InMemoryMediaStoreReader.PRIMARY_VOLUME)
        scan.files.mount("1234-abcd")
        world.reader = InMemoryMediaStoreReader(scan.files)
        world.job = world.job.copy(sources = listOf(AgentJobSource("docs", InMemoryMediaStoreReader.CLIENT_PATH, null)))
        scan.files.write(InMemoryMediaStoreReader.PRIMARY_VOLUME, "DCIM/a.jpg", "a".toByteArray(), scan.t0)
        scan.files.write("1234-abcd", "DCIM/b.jpg", "b".toByteArray(), scan.t0)
        server.result = { FileEntryResults.UNCHANGED }
        ready()
        world.complete()
        scan.clock.advance(Duration.ofDays(8))
        scan.files.delete("1234-abcd", "DCIM/b.jpg")

        ready()

        assertEquals(false, state().fullVerifyRequired)
        assertEquals(scan.clock.wallNow(), state().lastFullVerifyAt)
    }

    // 6
    @Test
    fun aContinuationThatConfirmsNothingDropsTheRestOfThePlan() {
        world.write("a", "b", "c", "d")
        scan.limits = scan.limits.copy(planMaxEntries = 1)
        server.result = { FileEntryResults.ERROR }
        ready()
        assertEquals(3, world.pending().size)
        world.complete()
        scan.clock.advance(Duration.ofHours(1))

        ready()

        assertEquals(RunKind.Continuation, world.lastRun().kind)
        assertTrue("${world.pending()}", world.pending().isEmpty())
    }

    // 6
    @Test
    fun theIndexKeepsTheDateOfTheSourceAndWhenTheChangeWasSeen() {
        backedUp("a")
        scan.clock.advance(Duration.ofDays(8))
        val seen = scan.clock.wallNow()
        scan.write("a", "bb")

        ready()

        assertEquals(seen, sent().single().mtime)
        assertEquals(scan.t0, scan.entry("a")!!.mtimeUtc)
        assertEquals(seen, scan.entry("a")!!.changeSeenAtUtc)
    }

    // 6
    @Test
    fun aRunThatIsNoLongerActiveEndsAtOnce() {
        world.write("a")
        server.batchError = { ProtocolException(409, "run_not_active") }
        server.getRunAnswer = { server.run!!.copy(state = RunState.ABANDONED) }

        val outcome = world.plan()

        assertTrue("$outcome", outcome is PlanOutcome.Ended)
        assertEquals(1, server.calls.count { it == "batch" })
        assertEquals(RunPhase.Failed, world.lastRun().phase)
    }

    // 6
    @Test
    fun aLinkTheCloseConvertsIsUploaded() {
        world.write("a", "b")
        server.result = { FileEntryResults.LINK }
        server.converted = { it == "a" }

        ready()

        assertEquals(mapOf("a" to "upload", "b" to "link"), world.read { rows() }.associate { it.relativePath to it.result })
        assertEquals("u-a", world.read { rows() }.single { it.relativePath == "a" }.uploadId)
    }

    // 6
    @Test
    fun aDeletionIgnoredForAFileForgetsTheEntry() {
        backedUp("a", "b")
        scan.files.delete("primary", "Docs/a")
        server.deletionResult = { DeletionEntryResults.IGNORED_CONFLICTS_WITH_FILE }

        ready()

        assertEquals(null, scan.entry("a"))
    }

    // 6
    @Test
    fun aRunThatLosesTheLeaseRecordsNothingMore() {
        world.write("a")
        server.beforeBatch = {
            scan.clock.advance(Duration.ofHours(1))
            val other = RunGate(scan.store, scan.clock, "boot-2", mutex = Mutex())
            runBlocking { assertNotNull(other.tryAcquire(LeaseKind.values().first())) }
        }

        assertEquals(PlanOutcome.Stopped, world.plan())

        assertEquals(null, scan.entry("a"))
    }

    // 6
    @Test
    fun aRunTheServerReplacedIsSuperseded() {
        world.write("a")
        server.batchError = { n -> if (n == 1) IOException("killed") else null }
        world.plan()
        val old = world.lastRun().id
        server.run = null
        scan.clock.advance(Duration.ofHours(1))

        ready()

        assertEquals("superseded", world.runs().single { it.id == old }.endReason)
        assertEquals(RunPhase.Uploading, world.runs().single { it.id != old }.phase)
    }

    /** A plan cut short, whose run was cancelled from the web while the process was dead. */
    private fun cancelledWhileDead() {
        world.write("a")
        server.batchError = { n -> if (n == 1) IOException("killed") else null }
        world.plan()
        val cancelled = server.run!!.copy(state = RunState.CANCELLED, endReason = "user_cancelled")
        server.getRunAnswer = { cancelled }
        server.run = null
        server.calls.clear()
        scan.clock.advance(Duration.ofHours(1))
    }

    @Test
    fun aRunCancelledWhileTheProcessWasDeadWaitsForTheNextPauta() {
        cancelledWhileDead()

        val outcome = world.plan()

        assertTrue("$outcome", outcome is PlanOutcome.Ended)
        assertEquals(emptyList<String>(), server.calls)
        assertEquals(RunPhase.Cancelled to "user_cancelled", world.lastRun().let { it.phase to it.endReason })
    }

    @Test
    fun anOrderGivenAfterTheCancelledRunStartedCopiesAgain() {
        cancelledWhileDead()
        world.read { putPendingUserRun(PendingUserRun(world.job.id, scan.clock.wallNow())) }

        ready()

        assertEquals(RunPhase.Uploading, world.lastRun().phase)
    }

    // 6
    @Test
    fun aRunOfANewerRevisionWaitsForTheNewList() {
        world.write("a")
        server.jobRevision = 2

        assertEquals(PlanOutcome.JobOutdated, world.plan())

        assertTrue(server.received.isEmpty())
    }

    // 6
    @Test
    fun aRunOfAnOlderRevisionIsCancelledAndOpenedAgain() {
        world.write("a")
        server.batchError = { n -> if (n == 1) IOException("killed") else null }
        world.plan()
        world.read { runs(world.job.id).forEach { deleteRun(it.id) } }
        world.job = world.job.copy(revision = 2)
        server.jobRevision = 2

        ready()

        assertEquals(1, server.cancels.size)
        assertEquals(2, server.opened)
    }

    // 6
    @Test
    fun aRunWithBatchesAndNothingLocalIsCancelled() {
        world.write("a")
        server.batchError = { n -> if (n == 2) IOException("killed") else null }
        world.write("b")
        scan.limits = scan.limits.copy(batchMaxEntries = 1)
        world.plan()
        world.read { runs(world.job.id).forEach { deleteRun(it.id) } }

        ready()

        assertEquals(1, server.cancels.size)
        assertEquals(2, server.opened)
    }

    // 6
    @Test
    fun aPlanAlreadyClosedGoesToClose() {
        world.write("a")
        server.batchError = { n -> if (n == 1) ProtocolException(409, "plan_closed") else null }
        server.closeAnswers += app.devicecloud.engine.protocol.ClosePlanOutcome.Uploading(0, 0, null)

        ready()

        assertEquals(1, server.closes.size)
    }

    // 6
    @Test
    fun anUnknownCodeInterruptsAndCancelsNothing() {
        world.write("a")
        server.batchError = { ProtocolException(409, "something_new") }

        val outcome = world.plan()

        assertTrue("$outcome", outcome is PlanOutcome.Interrupted)
        assertTrue(server.cancels.isEmpty())
    }

    // 6
    @Test
    fun aBatchWhoseAnswerIsLostIsSentWithTheSameBody() {
        world.write("a", "b")
        server.lostBatchAnswer = { n -> if (n == 1) IOException("lost") else null }
        assertTrue(world.plan() is PlanOutcome.Interrupted)

        ready()

        assertEquals(server.received[0].toJson().toString(), server.received[1].toJson().toString())
        assertEquals(1, server.batches.size)
    }

    // 6
    @Test
    fun aCloseWhoseAnswerIsLostIsClosedAgain() {
        world.write("a")
        server.lostCloseAnswer = { n -> if (n == 1) IOException("lost") else null }
        assertTrue(world.plan() is PlanOutcome.Interrupted)

        ready()

        assertEquals(2, server.closes.size)
        assertEquals(1, server.received.size)
        assertEquals(1, server.opened)
    }

    // 7
    @Test
    fun anAnswerWithoutOneResultPerEntryConfirmsNothing() {
        world.write("a", "b")
        server.result = { FileEntryResults.UNCHANGED }
        server.answer = { it.copy(entries = it.entries.take(1)) }

        val outcome = world.plan()

        assertTrue("$outcome", outcome is PlanOutcome.Interrupted)
        assertEquals(null, scan.entry("a"))
    }

    // 7
    @Test
    fun anAnswerOfAnotherBatchConfirmsNothing() {
        world.write("a")
        server.result = { FileEntryResults.UNCHANGED }
        server.answer = { it.copy(batchId = "another") }

        val outcome = world.plan()

        assertTrue("$outcome", outcome is PlanOutcome.Interrupted)
        assertEquals(null, scan.entry("a"))
    }

    // 8
    @Test
    fun whatTheServerDidNotAcceptBeforeItClosedThePlanIsWithdrawn() {
        world.write("a", "b")
        scan.limits = scan.limits.copy(batchMaxEntries = 1)
        server.batchError = { n -> if (n == 2) ProtocolException(409, "plan_closed") else null }
        server.closeAnswers += app.devicecloud.engine.protocol.ClosePlanOutcome.Uploading(0, 0, null)

        ready()

        assertEquals(listOf(ClosePlanRequest(1, 1, 0)), server.closes)
        assertEquals(listOf("upload", "withdrawn"), world.read { rows() }.map { it.result })
    }

    // 9
    @Test
    fun aSpaceBeingDeletedEndsTheRun() {
        world.write("a")
        server.closeError = { ProtocolException(409, "space_deleting") }

        val outcome = world.plan()

        assertTrue("$outcome", outcome is PlanOutcome.Ended)
        assertEquals(RunPhase.Failed, world.lastRun().phase)
    }

    private fun refusedOnce(code: String, status: Int) {
        world.write("a")
        server.batchError = { n -> if (n == 1) ProtocolException(status, code) else null }

        ready()

        assertEquals(1, server.cancels.size)
        assertEquals(2, server.opened)
    }

    // 9
    @Test
    fun aBatchTooLargeIsPlannedAgain() = refusedOnce("batch_too_large", 413)

    // 9
    @Test
    fun aPlanRefusedAsTooLargeIsPlannedAgain() = refusedOnce("plan_too_large", 413)

    // 9
    @Test
    fun anInvalidBatchIsPlannedAgain() = refusedOnce("invalid_batch", 400)

    // 10
    @Test
    fun aQuotaFailureLearntAfterwardsLeavesTheNote() {
        world.write("a")
        server.closeError = { ProtocolException(409, "run_not_active") }
        server.getRunAnswer = { server.run!!.copy(state = RunState.FAILED, endReason = "quota_exceeded") }

        val outcome = world.plan()

        assertTrue("$outcome", outcome is PlanOutcome.Ended)
        assertNotNull(world.note("quota_exceeded:${world.job.id}"))
    }

    // 11
    @Test
    fun aRunThatDoesNotStartDoesNotSpendTheRequestToRun() {
        world.write("a")
        val requested = world.job.copy(runRequested = true).toJson().toString()
        world.read { replaceJobs(listOf(JobCopy(world.job.id, 1, true, requested, scan.clock.wallNow()))) }
        server.jobRevision = 2

        assertEquals(PlanOutcome.JobOutdated, world.plan())

        assertTrue(world.read { jobs() }.single().json.contains("\"runRequested\":true"))
    }

    // 14
    @Test
    fun anEmptiedTreeIsReportedOncePerEmptyAncestor() {
        backedUp("keep", "t/a/x", "t/b/y", "t/c/d/z")
        listOf("t/a", "t/b", "t/c").forEach { scan.files.delete("primary", "Docs/$it") }

        ready()

        assertEquals(listOf("t" to ClientIssueCodes.SOURCE_SUSPICIOUS_EMPTY), issues())
        assertTrue(server.received.all { it.deletions.isEmpty() })
    }
}
