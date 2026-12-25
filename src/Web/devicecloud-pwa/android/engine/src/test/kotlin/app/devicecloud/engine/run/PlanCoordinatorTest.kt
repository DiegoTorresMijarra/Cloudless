package app.devicecloud.engine.run

import app.devicecloud.engine.protocol.v1.DeletionSummary
import app.devicecloud.engine.alert.AlertRules
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.EngineAlert
import app.devicecloud.engine.platform.JobCopy
import app.devicecloud.engine.platform.Notifier
import app.devicecloud.engine.session.SessionState
import java.time.Instant
import kotlinx.coroutines.runBlocking
import app.devicecloud.engine.platform.BaselineState
import app.devicecloud.engine.platform.BatchState
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.PlanItemKind
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.protocol.ClosePlanOutcome
import app.devicecloud.engine.protocol.v1.ClientIssueCodes
import app.devicecloud.engine.protocol.v1.ClosePlanRequest
import app.devicecloud.engine.protocol.v1.DeleteMode
import app.devicecloud.engine.protocol.v1.FileEntryResults
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.QuotaShortfall
import java.io.IOException
import java.time.Duration
import kotlin.time.Duration.Companion.seconds
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PlanCoordinatorTest {
    private val world = PlanWorld()
    private val server = world.server

    private fun files(count: Int) = (1..count).map { "f%04d".format(it) }

    private fun ready(outcome: PlanOutcome): PlanOutcome.ReadyToUpload {
        assertTrue("$outcome", outcome is PlanOutcome.ReadyToUpload)
        return outcome as PlanOutcome.ReadyToUpload
    }

    // Scenario: a plan in three batches.
    @Test
    fun aPlanOfThreeBatchesSavesEachBatchIdBeforeSendingIt() {
        world.scan.limits = world.scan.limits.copy(batchMaxEntries = 1000)
        world.write(*files(2500).toTypedArray())
        val savedBeforeSending = mutableListOf<Int>()
        server.beforeBatch = { savedBeforeSending += world.read { runBatches(runs(world.job.id).first().id).size } }

        ready(world.plan())

        assertEquals(listOf(1000, 1000, 500), server.received.map { it.entries.size })
        assertEquals(listOf(1, 2, 3), savedBeforeSending)
        assertEquals(listOf(ClosePlanRequest(3, 2500, 0)), server.closes)
        assertEquals(RunPhase.Uploading, world.lastRun().phase)
        assertEquals("run-1", world.lastRun().serverRunId)
        assertTrue(world.read { runBatches(lastRunId()) }.all { it.state == BatchState.Accepted })
    }

    private fun app.devicecloud.engine.platform.StateTransaction.lastRunId() = runs(world.job.id).first().id

    @Test
    fun aBatchStaysUnderTheByteLimit() {
        world.scan.limits = world.scan.limits.copy(batchMaxBytes = 700)
        world.write(*files(10).toTypedArray())

        ready(world.plan())

        assertTrue("${server.received.size}", server.received.size > 1)
        server.received.forEach { assertTrue(it.toJson().toString().toByteArray().size <= 700) }
        assertEquals(10, server.received.sumOf { it.entries.size })
    }

    // Scenario: resumption after the process is killed during the third batch.
    @Test
    fun aRunKilledDuringTheThirdBatchResendsItWithTheSameId() {
        world.scan.limits = world.scan.limits.copy(batchMaxEntries = 2)
        world.write(*files(6).toTypedArray())
        var third: String? = null
        server.batchError = { n -> if (n == 3) IOException("killed") else null }
        server.beforeBatch = {
            third = world.read { runBatches(lastRunId()) }.lastOrNull()?.batchId
        }

        val first = world.plan()
        assertTrue("$first", first is PlanOutcome.Interrupted)
        val lost = third
        server.batchError = { null }
        ready(world.plan())

        assertEquals(2, server.calls.count { it == "open" })
        assertEquals(1, server.opened)
        assertEquals(3, server.received.size)
        assertEquals(lost, server.received.last().batchId)
        assertEquals(6, server.received.flatMap { it.entries }.map { it.path }.toSet().size)
        assertEquals(6, server.received.sumOf { it.entries.size })
        assertEquals(1, world.runs().size)
    }

    // Scenario: the plan is closed with 507 quota_exceeded.
    @Test
    fun aQuotaExceededCloseFailsTheRunAndKeepsTheMissingBytes() {
        world.write("a", "b")
        server.closeAnswers += ClosePlanOutcome.QuotaExceeded(listOf(QuotaShortfall("device", 100, 40, 60)))

        val outcome = world.plan()

        assertTrue("$outcome", outcome is PlanOutcome.Ended)
        assertEquals(RunPhase.Failed, world.lastRun().phase)
        assertEquals("quota_exceeded", world.lastRun().endReason)
        val note = world.note("quota_exceeded:${world.job.id}")!!
        assertEquals(60, JSONObject(note.json).getLong("missingBytes"))
        assertEquals(1, server.closes.size)
        assertTrue(server.cancels.isEmpty())
    }

    private fun sent() = server.received.flatMap { it.entries }.map { it.path }.toSet()

    @Test
    fun whatIsSeenIsCopiedRunAfterRunBesideAFolderThatCannotBeRead() {
        world.write("a", "sub/x")
        world.scan.files.failListing("primary", "Docs/sub")

        ready(world.plan())
        assertEquals(setOf("a"), sent())
        world.complete()
        server.received.clear()
        world.write("b")

        ready(world.plan())

        assertEquals(setOf("a", "b"), sent())
        val state = world.read { sourceStates(world.job.id) }.single()
        assertEquals(BaselineState.None, state.baseline)
        // The source was read, so it is reconciled; what was not listed still has no baseline.
        assertNotNull(state.lastFullVerifyAt)
    }

    @Test
    fun aFolderThatStopsBeingReadableBlocksOnlyTheDeletions() {
        world.write("a", "gone", "sub/x")
        ready(world.plan())
        world.complete()
        server.received.clear()
        world.scan.clock.advance(Duration.ofDays(1))
        world.scan.files.delete("primary", "Docs/gone")
        world.scan.files.failListing("primary", "Docs/sub")
        world.write("c")

        ready(world.plan())

        assertTrue("${sent()}", "c" in sent())
        assertTrue(server.received.flatMap { it.entries }.none { it.path == "gone" || it.path.startsWith("sub/") })
    }

    @Test
    fun aScanThatMayNotBeOfTheSourceSendsNothing() {
        world.write("a", "b")
        world.scan.files.duringNextListing("primary", "Docs") { world.scan.memory.failProbe = true }

        world.plan()

        assertEquals(emptySet<String>(), sent())
    }

    // Scenario: weekly reconciliation.
    @Test
    fun aReconciliationSendsEveryFileAndTransfersNothing() {
        world.write("a", "b", "c")
        server.result = { FileEntryResults.UNCHANGED }
        ready(world.plan())
        world.complete()
        assertEquals(world.scan.clock.wallNow(), world.read { sourceStates(world.job.id) }.single().lastFullVerifyAt)
        world.scan.clock.advance(Duration.ofDays(8))
        server.received.clear()

        ready(world.plan())

        assertEquals(RunKind.FullVerify, world.lastRun().kind)
        assertEquals(listOf("a", "b", "c"), server.received.flatMap { it.entries }.map { it.path }.sorted())
        assertEquals(ClosePlanRequest(1, 3, 0), server.closes.last())
        val state = world.read { sourceStates(world.job.id) }.single()
        assertEquals(world.scan.clock.wallNow(), state.lastFullVerifyAt)
        assertEquals(false, state.fullVerifyRequired)
    }

    @Test
    fun aRunBetweenReconciliationsSendsOnlyWhatChanged() {
        world.write("a", "b", "c")
        server.result = { FileEntryResults.UNCHANGED }
        ready(world.plan())
        world.complete()
        world.scan.clock.advance(Duration.ofDays(1))
        world.scan.write("b", "other content", world.scan.t0.plusSeconds(60))
        server.received.clear()

        ready(world.plan())

        assertEquals(RunKind.Normal, world.lastRun().kind)
        assertEquals(listOf("b"), server.received.flatMap { it.entries }.map { it.path })
    }

    @Test
    fun aRenamedSourceKeepsItsIndexAndIsReconciledUnderTheNewName() {
        world.write("a")
        server.result = { FileEntryResults.UNCHANGED }
        ready(world.plan())
        world.complete()
        world.job = world.job.copy(sources = listOf(world.source.copy(name = "papers")))
        server.received.clear()

        ready(world.plan())

        assertEquals(RunKind.FullVerify, world.lastRun().kind)
        assertEquals(listOf("papers" to "a"), server.received.flatMap { it.entries }.map { it.source to it.path })
        assertEquals(listOf("papers"), world.read { sourceStates(world.job.id) }.map { it.sourceName })
        assertEquals(IndexState.Confirmed, world.read { indexEntry(world.job.id, "papers", "a") }!!.state)
    }

    // Scenario: 403 job_not_authorized when opening.
    @Test
    fun aJobThatIsNotAuthorizedIsNotRetried() {
        world.write("a")
        server.openError = ProtocolException(403, "job_not_authorized")

        val outcome = world.plan()

        assertEquals(PlanOutcome.Rejected("job_not_authorized"), outcome)
        assertEquals(listOf("open"), server.calls)
        assertEquals(1, world.runs().size)
        val run = world.lastRun()
        assertEquals(RunPhase.Failed, run.phase)
        assertEquals("job_not_authorized", run.endReason)
        assertNull(run.serverRunId)
    }

    // The refused attempt counts as the one of the pauta, and alerts as a failed run, once in 24 h.
    @Test
    fun aRefusedOpenAlertsOnceADayAndWaitsForTheNextPauta() {
        world.write("a")
        inTheCatalog(receivedAt = world.scan.clock.wallNow().minus(Duration.ofDays(1)))
        server.openError = ProtocolException(409, "job_target_unavailable")
        val alerts = mutableListOf<EngineAlert>()
        val rules = AlertRules(world.scan.store, world.scan.clock, recording(alerts), "1.0.0") { SessionState.Active }
        assertEquals(listOf(world.job.id), due())

        world.plan()
        runBlocking { rules.evaluate() }

        assertEquals(listOf(AlertKind.RunFailed), alerts.map { it.kind })
        assertEquals(emptyList<String>(), due())

        // The next pauta: refused again, and nothing more is said that day.
        world.scan.clock.advance(Duration.ofHours(2))
        assertEquals(listOf(world.job.id), due())
        world.plan()
        runBlocking { rules.evaluate() }
        assertEquals(1, alerts.size)
        assertEquals(2, world.runs().size)

        world.scan.clock.advance(Duration.ofHours(23))
        world.plan()
        runBlocking { rules.evaluate() }
        assertEquals(2, alerts.size)
    }

    // A copy asked for keeps its request until a run opens: every tick tries again.
    @Test
    fun aRequestRefusedAgainAndAgainKeepsOneRow() {
        world.write("a")
        world.job = world.job.copy(runRequested = true)
        server.openError = ProtocolException(409, "job_target_unavailable")
        world.plan()
        val first = world.lastRun()

        repeat(3) {
            world.scan.clock.advance(Duration.ofMinutes(15))
            world.plan()
        }

        val run = world.runs().single()
        assertEquals(first.id to world.scan.clock.wallNow(), run.id to run.startedAt)
        assertEquals(world.scan.clock.wallNow(), run.finishedAt)

        // The continuation: another reason is another row, and so is a copy of the pauta.
        server.openError = ProtocolException(403, "job_not_authorized")
        world.plan()
        assertEquals(2, world.runs().size)
        world.job = world.job.copy(runRequested = false)
        world.scan.clock.advance(Duration.ofMinutes(15))
        world.plan()
        assertEquals(3, world.runs().size)
    }

    @Test
    fun aRunLeftUnfinishedEndsWhenItsOpenIsRefused() {
        world.write("a", "b")
        server.batchError = { IOException("cut") }
        assertTrue(world.plan() is PlanOutcome.Interrupted)
        server.openError = ProtocolException(409, "job_target_unavailable")

        world.plan()

        val run = world.runs().single()
        assertEquals(RunPhase.Failed, run.phase)
        assertEquals("job_target_unavailable", run.endReason)
        assertEquals(emptyList<Any>(), world.pending())
    }

    // Not failures: the catalog says so at its next query.
    @Test
    fun aDisabledOrDeletedJobLeavesNoRun() {
        world.write("a")
        for (code in listOf("job_disabled", "job_not_found")) {
            server.openError = ProtocolException(409, code)

            assertEquals(PlanOutcome.Rejected(code), world.plan())

            assertEquals(emptyList<Any>(), world.runs())
        }
    }

    private fun inTheCatalog(receivedAt: Instant) = world.read {
        replaceJobs(listOf(JobCopy(world.job.id, 1, true, world.job.toJson().toString(), receivedAt)))
    }

    private fun due() = runBlocking { world.scheduler.due().map { it.job.id } }

    private fun recording(alerts: MutableList<EngineAlert>) = object : Notifier {
        override fun alert(alert: EngineAlert) {
            alerts += alert
        }

        override fun clear(kind: AlertKind, key: String) = Unit
    }

    @Test
    fun aRunLimitHoldsTheScheduler() {
        world.write("a")
        world.read { replaceJobs(listOf(app.devicecloud.engine.platform.JobCopy(world.job.id, 1, true, world.job.toJson().toString(), world.scan.clock.wallNow()))) }
        server.openError = ProtocolException(429, "run_limit_exceeded", retryAfter = 600.seconds)

        val outcome = world.plan()

        assertEquals(PlanOutcome.Deferred(600.seconds), outcome)
        // `due()` does not look at the hold: `enqueue()` is who respects it.
        assertTrue(world.read { config("scheduler.runHold") } != null)
    }

    // Scenario: a plan too large (250000 candidates against planMaxEntries 200000, scaled down).
    @Test
    fun aPlanTooLargeSendsTheFilesThatFitAndContinuesWithTheRest() {
        world.write(*files(3).toTypedArray())
        server.result = { FileEntryResults.UNCHANGED }
        ready(world.plan())
        world.complete()
        world.scan.clock.advance(Duration.ofDays(1))
        world.scan.files.delete("primary", "Docs/f0001")
        val added = (1..250).map { "g%04d".format(it) }
        world.write(*added.toTypedArray())
        world.scan.limits = world.scan.limits.copy(batchMaxEntries = 100, planMaxEntries = 200)
        server.result = { FileEntryResults.UNCHANGED }
        server.received.clear()

        ready(world.plan())

        assertEquals(added.take(200), server.received.flatMap { it.entries }.map { it.path })
        assertTrue(server.received.all { it.deletions.isEmpty() })
        assertEquals(51, world.pending().size)
        assertEquals(listOf(PlanItemKind.Deletion), world.pending().takeLast(1).map { it.kind })
        world.complete()
        world.scan.clock.advance(Duration.ofHours(1))
        // Not scanned again: a file that appears now waits for the next scan.
        world.write("h")
        server.received.clear()

        ready(world.plan())

        assertEquals(RunKind.Continuation, world.lastRun().kind)
        assertEquals(added.drop(200), server.received.flatMap { it.entries }.map { it.path })
        assertEquals(listOf("f0001"), server.received.flatMap { it.deletions }.map { it.path })
        assertTrue(world.pending().isEmpty())
    }

    @Test
    fun aContinuationThatConfirmsNothingOpensNoOther() {
        world.write(*files(4).toTypedArray())
        world.scan.limits = world.scan.limits.copy(planMaxEntries = 2)
        server.result = { FileEntryResults.ERROR }
        ready(world.plan())
        world.complete()

        ready(world.plan())

        assertTrue(world.pending().isEmpty())
    }

    // What the alert of mass deletions is made of (app-android.md §10).
    @Test
    fun theRunKeepsHowManyDeletionsItsCloseLeftWaiting() {
        world.write("a")
        server.closeAnswers += ClosePlanOutcome.Uploading(0, 0, DeletionSummary(0, 150, 0))

        ready(world.plan())

        assertEquals(150, JSONObject(world.lastRun().statsJson ?: "{}").optInt("pendingDeletions", -1))
    }

    @Test
    fun theIndexFollowsEachResultAndDeletionsWaitForTheClose() {
        world.write("same", "linked", "sent", "gone")
        server.result = { FileEntryResults.UNCHANGED }
        ready(world.plan())
        world.complete()
        world.scan.clock.advance(Duration.ofDays(8))
        world.scan.files.delete("primary", "Docs/gone")
        server.result = {
            when (it) {
                "linked" -> FileEntryResults.LINK
                "sent" -> FileEntryResults.UPLOAD
                else -> FileEntryResults.UNCHANGED
            }
        }
        var goneAtClose: IndexState? = null
        server.closeAnswers += ClosePlanOutcome.Linking(0, 1)
        server.beforeBatch = { goneAtClose = world.scan.entry("gone")?.state }

        ready(world.plan())

        assertEquals(IndexState.Confirmed, world.scan.entry("same")!!.state)
        assertEquals(world.lastRun().scanId, world.scan.entry("same")!!.lastSeenScanId)
        assertEquals(IndexState.Pending, world.scan.entry("linked")!!.state)
        assertEquals(IndexState.Pending, world.scan.entry("sent")!!.state)
        assertNull(world.scan.entry("sent")!!.confirmedAt)
        assertEquals(IndexState.Confirmed, goneAtClose)
        assertEquals(IndexState.DeletionReported, world.scan.entry("gone")!!.state)
        assertEquals(listOf(1.seconds), world.pauses)
    }

    @Test
    fun aDeletionThatReappearsBeforeItsBatchIsNotSent() {
        world.write("a", "b")
        server.result = { FileEntryResults.UNCHANGED }
        ready(world.plan())
        world.complete()
        world.scan.clock.advance(Duration.ofDays(1))
        world.scan.files.delete("primary", "Docs/a")
        world.write("c")
        world.scan.limits = world.scan.limits.copy(batchMaxEntries = 1)
        server.received.clear()
        server.beforeBatch = { if (server.received.isEmpty()) world.write("a") }

        ready(world.plan())

        assertTrue(server.received.all { it.deletions.isEmpty() })
        assertEquals(IndexState.Confirmed, world.scan.entry("a")!!.state)
    }

    @Test
    fun aMissingBatchOnCloseIsSentAgain() {
        world.write("a", "b")
        world.scan.limits = world.scan.limits.copy(batchMaxEntries = 1)
        server.closeAnswers += ClosePlanOutcome.Incomplete(ClosePlanRequest(2, 2, 0), ClosePlanRequest(1, 1, 0))

        ready(world.plan())

        assertEquals(4, server.received.size)
        assertEquals(2, server.received.map { it.batchId }.toSet().size)
        assertEquals(2, server.closes.size)
    }

    @Test
    fun aReusedBatchIdIsReplacedOnce() {
        world.write("a")
        server.batchError = { n -> if (n == 1) ProtocolException(409, "batch_id_reused") else null }
        var first: String? = null
        server.beforeBatch = { if (first == null) first = world.read { runBatches(lastRunId()) }.single().batchId }

        ready(world.plan())

        assertNotEquals(first, server.received.single().batchId)
    }

    @Test
    fun aStopLeavesTheRunForAnotherSliceWhichScansAgain() {
        world.write("a")
        world.scan.stop.stop(StopReason.SystemStopped)

        assertEquals(PlanOutcome.Stopped, world.plan())

        assertTrue(server.received.isEmpty())
    }

    @Test
    fun aDeviceThatKeepsFilesSendsNoDeletions() {
        world.job = world.job.copy(deleteMode = DeleteMode.KEEP)
        world.write("a", "b")
        server.result = { FileEntryResults.UNCHANGED }
        ready(world.plan())
        world.complete()
        world.scan.files.delete("primary", "Docs/a")
        world.scan.clock.advance(Duration.ofDays(1))
        server.received.clear()

        ready(world.plan())

        assertTrue(server.received.all { it.deletions.isEmpty() })
    }

    private fun backedUp(vararg paths: String) {
        world.write(*paths)
        server.result = { FileEntryResults.UNCHANGED }
        ready(world.plan())
        world.complete()
        world.scan.clock.advance(Duration.ofDays(1))
        server.received.clear()
    }

    private fun issues() = world.read { runIssues(lastRunId()) }.map { Triple(it.sourceName, it.relativePath, it.code) }

    private fun emptyFolder(path: String) = Triple("docs", path, ClientIssueCodes.SOURCE_SUSPICIOUS_EMPTY)

    // Q147: an empty folder deletes nothing and is reported once per folder and run, over several pages.
    @Test
    fun anEmptiedFolderSendsNoDeletionAndIsReportedOnce() {
        backedUp("keep", "sub/a", "sub/b", "two/c")
        world.scan.settings = world.scan.settings.copy(batchSize = 1)
        listOf("sub/a", "sub/b", "two/c").forEach { world.scan.files.delete("primary", "Docs/$it") }

        ready(world.plan())

        assertTrue(server.received.all { it.deletions.isEmpty() })
        assertEquals(listOf(emptyFolder("sub"), emptyFolder("two")), issues())
        assertEquals(IndexState.Confirmed, world.scan.entry("sub/a")!!.state)
    }

    @Test
    fun aFolderEmptiedJustBeforeItsDeletionIsSentIsReportedOnce() {
        backedUp("sub/a", "sub/b", "sub/keep")
        world.scan.files.delete("primary", "Docs/sub/a")
        world.scan.files.delete("primary", "Docs/sub/b")
        world.write("new")
        world.scan.limits = world.scan.limits.copy(batchMaxEntries = 1)
        server.beforeBatch = { if (server.received.isEmpty()) world.scan.files.delete("primary", "Docs/sub/keep") }

        ready(world.plan())

        assertTrue(server.received.all { it.deletions.isEmpty() })
        assertEquals(listOf(emptyFolder("sub")), issues())
    }
}
