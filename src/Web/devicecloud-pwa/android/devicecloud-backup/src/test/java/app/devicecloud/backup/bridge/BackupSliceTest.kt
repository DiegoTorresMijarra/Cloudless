package app.devicecloud.backup.bridge

import android.app.NotificationManager
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.launch
import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.emitAll
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.withTimeout
import android.content.Context
import android.content.Intent
import android.os.BatteryManager
import kotlinx.coroutines.flow.first
import java.util.concurrent.CountDownLatch
import app.devicecloud.engine.session.UnlinkMode
import android.net.NetworkCapabilities.NET_CAPABILITY_NOT_METERED
import android.os.Looper
import androidx.test.core.app.ApplicationProvider
import androidx.work.Configuration
import androidx.work.WorkInfo
import androidx.work.WorkManager
import androidx.work.testing.SynchronousExecutor
import androidx.work.testing.TestDriver
import androidx.work.testing.WorkManagerTestInitHelper
import app.devicecloud.backup.platform.AndroidNotifier
import app.devicecloud.backup.platform.WorkManagerScheduler
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.ExecutionContext
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.schedule.holdStoppedRuns
import app.devicecloud.engine.platform.Severity
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.platform.fakes.FakeFileSystem
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import app.devicecloud.engine.platform.fakes.InMemorySourceReader
import java.time.Duration
import java.time.Instant
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import okhttp3.mockwebserver.SocketPolicy
import org.json.JSONArray
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

/** The whole copy: WorkManager, the slice, the engine and a server that keeps the protocol. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [29, 33, 36])
class BackupSliceTest {
    private val context: Context = ApplicationProvider.getApplicationContext()
    private val http = MockWebServer()
    private val server = FakeBackupServer(http, DEVICE)
    private val vault = InMemoryCredentialStore()
    private val files = FakeFileSystem()
    private lateinit var workManager: WorkManager
    private lateinit var driver: TestDriver
    private lateinit var graph: AgentGraph

    @Before
    fun start() {
        WorkManagerTestInitHelper.initializeTestWorkManager(
            context,
            Configuration.Builder().setExecutor(SynchronousExecutor()).build(),
        )
        workManager = WorkManager.getInstance(context)
        driver = checkNotNull(WorkManagerTestInitHelper.getTestDriver(context))
        AgentGraph.replaceForTest(context, vault)
        graph = AgentGraph.of(context)
        graph.sourceReaders = { listOf(InMemorySourceReader(files)) }
        // In the background, so that a slice has its time limit.
        graph.appVisible = { false }
        files.mount("v")
        files.write("v", "DCIM/a.jpg", "first".toByteArray(), Instant.parse("2026-01-01T10:00:00Z"))
        files.write("v", "DCIM/b.jpg", "second".toByteArray(), Instant.parse("2026-01-01T10:00:00Z"))
        http.dispatcher = server
        http.start()
        runBlocking {
            vault.save(StoredCredential("refresh", DEVICE, listOf(http.url("/").toString()), Instant.now(), confirmed = true))
        }
    }

    @After
    fun stop() {
        workManager.cancelAllWork().result.get()
        AgentGraph.replaceForTest(null, null)
        http.shutdown()
    }

    @Test
    fun aClosedSliceAndAStopSayThatTheStatusChanged() = runBlocking {
        val changes = CopyOnWriteArrayList<Unit>()
        val listening = launch(Dispatchers.Unconfined) { graph.statusChanges.collect { changes += it } }
        graph.runSlice = RunSlice { _, _ -> SliceOutcome.Done }

        graph.copyNow("job", context, StopController())
        val closed = changes.size
        // With nothing running: the orders and the open runs are held all the same.
        graph.stopByUser().join()

        listening.cancelAndJoin()
        assertEquals(1 to 2, closed to changes.size)
    }

    @Test
    fun aCopyAskedForRightAfterStoppingIsDoneOnceTheStoppedOneHasLeft() = runBlocking {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        refresh()
        val reached = CompletableDeferred<Unit>()
        val release = CompletableDeferred<Unit>()
        graph.sourceReaders = { listOf(PausedScan(InMemorySourceReader(files), reached, release)) }
        val stopped = launch(Dispatchers.IO) { graph.copyNow(JOB, context, graph.runControl.open()) }
        reached.await()

        graph.stopByUser().join()
        // The stopped copy has not left yet: this one only leaves its order.
        graph.copyNow(JOB, context, graph.runControl.open())
        release.complete(Unit)
        stopped.join()
        assertEquals("completed before the continuation", emptyList<String>(), server.completed)

        runTheWork()
        assertEquals(listOf(JOB), server.completed)
        assertEquals(emptyList<PendingUserRun>(), graph.store.transaction { pendingUserRuns() })
    }

    @Test
    fun aCopyNowTheSystemNeverStartedIsDoneByTheNextTick() = runBlocking {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        refresh()

        // Asked for, and lost before anything ran it: a restart of the phone with the order still waiting.
        AgentRunCommands(graph).runNow(JOB)
        startTheTick()
        await(WorkManagerScheduler.TICK) { it.state == WorkInfo.State.ENQUEUED && server.requests.count { r -> "jobs" in r } > 1 }
        runTheWork()

        assertEquals(listOf(JOB), server.completed)
        assertEquals(emptyList<PendingUserRun>(), graph.store.transaction { pendingUserRuns() })
    }

    @Test
    fun aCopyNowTheServerRefusesAlertsAndIsNotAskedForAgain() = runBlocking {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        refresh()
        server.override = { request ->
            val opens = request.method == "POST" && request.requestUrl!!.encodedPath == "/api/backup/runs"
            if (opens) server.problem(409, "job_target_unavailable") else null
        }

        copyNow(JOB)

        assertTrue("No alert: ${server.requests}", alert(AlertKind.RunFailed, JOB) != null)
        assertEquals(emptyList<PendingUserRun>(), graph.store.transaction { pendingUserRuns() })
        // The continuation: the order is spent and the pauta is not yet due.
        val opened = server.requests.count { it == "POST /api/backup/runs" }
        startTheTick()
        assertEquals(emptyList<Any>(), workManager.getWorkInfosForUniqueWork(WorkManagerScheduler.RUN).get())
        assertEquals(opened, server.requests.count { it == "POST /api/backup/runs" })
    }

    @Test
    fun aDueJobIsCopiedAndTheIndexIsConfirmed() {
        server.jobs = listOf(server.job(JOB, PHOTOS))

        makeDue(JOB)
        startTheTick()
        runTheWork()

        assertEquals(listOf(JOB), server.completed)
        assertEquals(setOf("a.jpg", "b.jpg"), server.uploaded.toSet())
        assertEquals(listOf(IndexState.Confirmed, IndexState.Confirmed), index(JOB).map { it.state })
        assertEquals(emptyList<String>(), server.violations)
    }

    @Test
    fun aJobThatAlwaysFailsDoesNotHoldTheOthersAndEndsUpAlerting() = runBlocking {
        server.jobs = listOf(server.job(JOB, PHOTOS), server.job("second", PHOTOS))
        server.override = { request ->
            val opensTheFirst = request.requestUrl!!.encodedPath == "/api/backup/runs" &&
                request.method == "POST" && request.body.clone().readUtf8().contains("\"$JOB\"")
            if (opensTheFirst) server.problem(500, "internal_error") else null
        }
        makeDue(JOB, "second")
        startTheTick()

        attempt(1)
        assertEquals(listOf("second"), server.completed)

        // The continuation: what falls due later is still copied, though the failing one goes on failing.
        server.jobs = server.jobs + server.job("third", PHOTOS)
        makeDue("third")
        // The answer of that query replaced the run that waited: it counts its attempts anew.
        attempt(1)
        assertEquals(listOf("second", "third"), server.completed)
        assertEquals(null, graph.store.transaction { alertState(AlertKind.RunFailed, JOB) })

        attempt(2)
        assertTrue(graph.store.transaction { alertState(AlertKind.RunFailed, JOB) } != null)
    }

    @Test
    fun aJobThatStoppedTheSliceIsNotTheFirstOfTheNextOne() {
        server.jobs = listOf(server.job(JOB, PHOTOS), server.job("second", PHOTOS))
        server.override = { request ->
            // The connection is lost each time in the middle of the answer that opens the run of the first one.
            if (opensTheRunOf(request, JOB)) {
                MockResponse().setBody("x".repeat(100)).setSocketPolicy(SocketPolicy.DISCONNECT_DURING_RESPONSE_BODY)
            } else {
                null
            }
        }
        makeDue(JOB, "second")
        startTheTick()

        attempt(1)
        attempt(2)

        assertEquals(listOf("second"), server.completed)
        // The continuation: the first one is still tried, and is copied once the network lets it.
        server.override = { null }
        runTheWork()
        assertEquals(listOf("second", JOB), server.completed)
    }

    @Test
    fun anOutageOfTheServerNeverAlerts() = runBlocking {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        server.override = { request ->
            if (request.requestUrl!!.encodedPath == "/api/backup/runs") server.problem(502, "bad_gateway") else null
        }
        makeDue(JOB)
        startTheTick()

        (1..4).forEach(::attempt)

        assertEquals(null, graph.store.transaction { alertState(AlertKind.RunFailed, JOB) })
        assertEquals(null, graph.store.transaction { config("job.failures:$JOB") })
    }

    private fun opensTheRunOf(request: RecordedRequest, jobId: String) =
        request.requestUrl!!.encodedPath == "/api/backup/runs" && request.method == "POST" &&
            request.body.clone().readUtf8().contains("\"$jobId\"")

    @Test
    fun aRunThatGoesOnFailingStopsAskingForRetriesAndTheNextOneStartsAnew() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        server.override = { request -> failingRuns(request) }
        makeDue(JOB)
        startTheTick()
        (1..4).forEach(::attempt)

        val last = runTheWork()
        assertEquals(WorkInfo.State.SUCCEEDED, last.state)

        // The continuation: the next answer of the tick enqueues one without the delay of those attempts.
        server.override = { null }
        runBlocking { graph.jobs.refresh() }
        assertEquals(1, runTheWork(after = last).runAttemptCount)
        assertEquals(listOf(JOB), server.completed)
    }

    @Test
    fun aGoodAnswerReplacesARunThatWaitsForItsBackoff() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        server.override = { request -> failingRuns(request) }
        makeDue(JOB)
        startTheTick()
        attempt(1)
        val waiting = await(WorkManagerScheduler.RUN) { it.state == WorkInfo.State.ENQUEUED }

        server.override = { null }
        runBlocking { graph.jobs.refresh() }

        val replaced = await(WorkManagerScheduler.RUN) { it.state == WorkInfo.State.ENQUEUED }
        assertEquals(false to 0, (replaced.id == waiting.id) to replaced.runAttemptCount)
        runTheWork()
        assertEquals(listOf(JOB), server.completed)
    }

    @Test
    fun aTickWithoutAServerGoesBackToItsIntervalAfterAFewRetries() {
        server.override = { request ->
            if (request.requestUrl!!.encodedPath == "/api/backup/device/jobs") server.problem(500, "internal_error") else null
        }
        startTheTick()
        val tick = { workManager.getWorkInfosForUniqueWork(WorkManagerScheduler.TICK).get().single() }
        (1..4).forEach { number ->
            await(WorkManagerScheduler.TICK) { it.state == WorkInfo.State.ENQUEUED && it.runAttemptCount == number }
            driver.setInitialDelayMet(tick().id)
            driver.setPeriodDelayMet(tick().id)
            driver.setAllConstraintsMet(tick().id)
        }

        await(WorkManagerScheduler.TICK) { it.state == WorkInfo.State.ENQUEUED && it.runAttemptCount == 0 }
    }

    private fun failingRuns(request: RecordedRequest): MockResponse? =
        if (request.requestUrl!!.encodedPath == "/api/backup/runs") server.problem(500, "internal_error") else null

    /** Lets the run that waits start, and waits for it to ask for the retry number [number]. */
    private fun attempt(number: Int) {
        val work = await(WorkManagerScheduler.RUN) { it.state == WorkInfo.State.ENQUEUED }
        driver.setInitialDelayMet(work.id)
        driver.setAllConstraintsMet(work.id)
        await(WorkManagerScheduler.RUN) {
            it.id == work.id && it.state == WorkInfo.State.ENQUEUED && it.runAttemptCount == number
        }
    }

    @Test
    fun filesThatDisappearAfterThePlanDoNotHoldTheOpenUploadsOfTheDevice() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        val gone = (0..9).map { "0-gone-$it.jpg" }
        // The two that stay go after them.
        listOf("a.jpg", "b.jpg").forEach { files.delete("v", "DCIM/$it") }
        gone.forEach { files.write("v", "DCIM/$it", it.toByteArray(), Instant.parse("2026-01-01T10:00:00Z")) }
        listOf("a.jpg", "b.jpg").forEach {
            files.write("v", "DCIM/$it", "kept $it".toByteArray(), Instant.parse("2026-01-01T10:00:00Z"))
        }
        server.created = { path -> if (path in gone) files.delete("v", "DCIM/$path") }
        refresh()

        copyNow(JOB)

        assertEquals("open uploads", 0, server.openUploads)
        assertEquals(setOf("a.jpg", "b.jpg"), server.uploaded.toSet())
        assertEquals(listOf(JOB), server.completed)
        assertEquals(emptyList<String>(), server.violations)
    }

    @Test
    fun aSliceCutShortIsContinuedByTheNextOne() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        val uploading = CompletableDeferred<Unit>()
        val slices = AtomicInteger()
        graph.deadlineWait = {
            if (slices.incrementAndGet() == 1) uploading.await() else awaitCancellation()
        }
        server.override = { request ->
            if (request.method == "PATCH" && uploading.complete(Unit)) {
                MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE)
            } else {
                null
            }
        }

        makeDue(JOB)
        startTheTick()
        val first = runTheWork()
        assertEquals(emptyList<String>(), server.completed)
        runTheWork(after = first)

        assertEquals(listOf(JOB), server.completed)
        assertEquals("The run is the same one", 1, server.runs.size)
        assertEquals(listOf(IndexState.Confirmed, IndexState.Confirmed), index(JOB).map { it.state })
        assertEquals(emptyList<String>(), server.violations)
    }

    @Test
    fun copyNowCopiesThoughTheConditionsDoNotHold() {
        server.jobs = listOf(server.job(JOB, PHOTOS, wifiOnly = true))
        refresh()

        copyNow(JOB)

        assertEquals(listOf(JOB), server.completed)
        assertEquals(0, runBlocking { graph.store.transaction { pendingUserRuns().size } })
        assertEquals(emptyList<String>(), server.violations)
    }

    @Test
    fun copyNowTakesUpTheRunTheUserHadStopped() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        refresh()
        val open = LocalRun(
            "held", JOB, 1, null, "scheduled", RunKind.Normal, RunPhase.Planning, "scan", Instant.now(),
            null, null, null,
        )
        runBlocking {
            graph.store.transaction { putRun(open) }
            graph.store.holdStoppedRuns(graph.clock)
        }
        val stop = StopController()
        server.override = { request ->
            if (request.path == "/api/backup/runs") {
                stop.stop(StopReason.SystemStopped)
                server.problem(502, "bad_gateway")
            } else {
                null
            }
        }

        runBlocking { graph.copyNow(JOB, context, stop) }

        val due = runBlocking { checkNotNull(graph.jobs.link()).scheduler.due() }
        assertEquals(listOf("held"), due.map { it.resume?.id })
    }

    @Test
    fun aDueJobWithoutItsConditionsWaitsAndTheOtherIsCopied() {
        server.jobs = listOf(server.job(JOB, PHOTOS, wifiOnly = true), server.job(OTHER, PHOTOS))
        makeDue(JOB)
        workManager.cancelAllWork().result.get()

        copyNow(OTHER)

        assertEquals(listOf(OTHER), server.completed)
        assertEquals(listOf(OTHER), server.runs.map { it.jobId })
        val next = await(WorkManagerScheduler.RUN) { it.state == WorkInfo.State.ENQUEUED }
        assertEquals(true, next.constraints.requiredNetworkRequest?.hasCapability(NET_CAPABILITY_NOT_METERED))
        assertTrue(next.initialDelayMillis > 0)
    }

    @Test
    fun jobsThatWaitForDifferentThingsWaitForThoseOfOneOfThem() {
        server.jobs = listOf(
            server.job(JOB, PHOTOS, wifiOnly = true),
            server.job(OTHER, PHOTOS, chargingOnly = true),
            server.job("job-asked", PHOTOS),
        )
        makeDue(JOB, OTHER)
        workManager.cancelAllWork().result.get()
        @Suppress("DEPRECATION")
        context.sendStickyBroadcast(Intent(Intent.ACTION_BATTERY_CHANGED).putExtra(BatteryManager.EXTRA_PLUGGED, 0))

        copyNow("job-asked")

        assertEquals(listOf("job-asked"), server.completed)
        // Never for nothing, which neither of them could use; Wi-Fi before being plugged in (§7.1).
        val next = await(WorkManagerScheduler.RUN) { it.state == WorkInfo.State.ENQUEUED }
        assertEquals(true, next.constraints.requiredNetworkRequest?.hasCapability(NET_CAPABILITY_NOT_METERED))
        assertEquals(false, next.constraints.requiresCharging())
    }

    @Test
    fun aJobTheServerRejectsDoesNotStopTheOthers() {
        server.jobs = listOf(server.job(JOB, PHOTOS), server.job(OTHER, PHOTOS))
        server.override = { request ->
            if (request.path == "/api/backup/runs" && request.body.clone().readUtf8().contains("\"$JOB\"")) {
                server.problem(403, "job_not_authorized")
            } else {
                null
            }
        }

        makeDue(JOB, OTHER)
        startTheTick()
        runTheWork()

        assertEquals(listOf(OTHER), server.completed)
    }

    @Test
    fun aServerThatFailsKeepsTheOrderAndTriesLater() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        refresh()
        workManager.cancelAllWork().result.get()
        server.override = { request ->
            if (request.path!!.endsWith("/manifest")) server.problem(500, "unavailable") else null
        }

        copyNow(JOB)

        assertEquals(emptyList<String>(), server.completed)
        assertEquals(listOf(JOB), runBlocking { graph.store.transaction { pendingUserRuns().map { it.jobId } } })
        val next = await(WorkManagerScheduler.RUN) { it.state == WorkInfo.State.ENQUEUED }
        assertTrue("It does not try again at once", next.initialDelayMillis > 0)
    }

    @Test
    fun aSourceNobodyReadsIsAnIssueAndTheRestIsCopied() {
        server.jobs = listOf(server.job(JOB, PHOTOS, "nothing://here"))

        makeDue(JOB)
        startTheTick()
        runTheWork()

        assertEquals(listOf(JOB), server.completed)
        assertEquals(2, server.uploaded.size)
        assertEquals(listOf("client_source_not_found"), server.issues)
    }

    @Test
    fun anOutdatedJobIsAskedForAgainBeforeTryingAgain() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        refresh()
        workManager.cancelAllWork().result.get()
        server.jobs = listOf(server.job(JOB, PHOTOS, revision = 2))

        copyNow(JOB)

        assertEquals(listOf(JOB), server.completed)
        assertEquals(2, server.requests.count { it == "GET /api/backup/device/jobs" })
        assertEquals(emptyList<String>(), server.violations)
    }

    @Test
    fun theJobIsAnnouncedBeforeItsRunAndItsProgressFollowsAtABoundedPace() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        makeDue(JOB)
        graph.progressWait = { delay(20) }
        server.override = { request ->
            if (request.method == "PATCH") Thread.sleep(300)
            null
        }
        val calls = CopyOnWriteArrayList<Pair<String, RunProgress>>()
        val recorder = object : ExecutionContext {
            override val deadline = null
            override val stopSignal = StopController()

            override suspend fun promoteToForeground(progress: RunProgress): Boolean {
                calls += "promote with ${server.runs.size} runs" to progress
                return true
            }

            override suspend fun reportProgress(progress: RunProgress) {
                calls += "report" to progress
            }
        }

        val outcome = runBlocking {
            val permit = checkNotNull(graph.runGate.tryAcquire(LeaseKind.Worker))
            graph.runSlice.run(permit, recorder).also { graph.runGate.release(permit) }
        }

        assertEquals(SliceOutcome.Done, outcome)
        assertTrue("The Job is announced", calls.isNotEmpty())
        assertEquals("promote with 0 runs", calls.first().first)
        val reported = calls.filter { it.first == "report" }.map { it.second }
        assertTrue("Bytes are reported: $reported", reported.any { it.phase == RunPhase.Uploading && it.bytesDone > 0 })
        assertEquals("Only changes are reported", reported.size, reported.zipWithNext().count { it.first != it.second } + 1)
    }

    @Test
    fun aCopyNowWhileTheRunWorkIsRunningOpensNoOtherRunAndRunsWhenItEnds() {
        files.write("v", "Docs/c.txt", "third".toByteArray(), Instant.parse("2026-01-01T10:00:00Z"))
        server.jobs = listOf(server.job(JOB, PHOTOS), server.job(OTHER, "mem-tree://v/Docs"))
        refresh()
        makeDue(JOB)
        val scanning = CompletableDeferred<Unit>()
        val release = CompletableDeferred<Unit>()
        val inner = InMemorySourceReader(files)
        graph.sourceReaders = { listOf(PausedScan(inner, scanning, release)) }
        startTheTick()
        val work = await(WorkManagerScheduler.RUN) { it.state == WorkInfo.State.ENQUEUED }
        driver.setInitialDelayMet(work.id)
        driver.setAllConstraintsMet(work.id)
        runBlocking { withTimeout(30_000) { scanning.await() } }

        copyNow(OTHER)
        val whileRunning = server.runs.map { it.jobId }
        release.complete(Unit)
        await(WorkManagerScheduler.RUN) { it.id == work.id && it.state.isFinished }

        assertEquals("only the Run of the owner of the lease", listOf(JOB), whileRunning)
        assertEquals(listOf(JOB, OTHER), server.completed)
        assertEquals(emptyList<String>(), server.violations)
    }

    @Test
    fun aTickAndASliceThatNeedATokenAtOnceExchangeTheRefreshOnce() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        refresh()
        // A new process: the Job is known and there is no access token at hand, as when it has expired.
        AgentGraph.replaceForTest(context, vault)
        graph = AgentGraph.of(context)
        graph.sourceReaders = { listOf(InMemorySourceReader(files)) }
        graph.appVisible = { false }
        server.requests.clear()
        // Held, so that the second one asks while the first exchange is in flight.
        server.override = { request ->
            if (request.path == "/connect/token") server.token().setHeadersDelay(1, TimeUnit.SECONDS) else null
        }

        runBlocking {
            val tick = launch(Dispatchers.IO) { graph.jobs.refresh() }
            graph.copyNow(JOB, context, StopController())
            tick.join()
        }

        assertEquals(listOf(JOB), server.completed)
        assertEquals(1, server.requests.count { it == "POST /connect/token" })
        assertEquals(emptyList<String>(), server.violations)
    }

    @Test
    fun aCopyThatLeavesAFileOutForTheQuotaIsAlertedWhenItEnds() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        refresh()
        server.override = { request ->
            if (!request.path!!.endsWith("/complete")) {
                null
            } else {
                val report = JSONObject().put("runId", server.runs.single().id)
                    .put("state", "completed_with_errors").put("stats", emptyStats())
                    .put(
                        "issues",
                        JSONArray().put(
                            JSONObject().put("path", "source0/a.jpg").put("code", "quota_exceeded").put("severity", "error"),
                        ),
                    )
                MockResponse().setBody(report.toString())
            }
        }

        copyNow(JOB)

        assertTrue("No alert: ${server.requests}", alert(AlertKind.RunFailed, JOB) != null)
    }

    @Test
    fun theDeletionsWaitingAreAlertedWhileTheCopyStillUploads() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        server.pendingConfirmation = 3
        refresh()
        graph.progressWait = { delay(20) }
        val alerted = CompletableDeferred<Boolean>()
        server.override = { request ->
            if (request.method == "PATCH" && !alerted.isCompleted) {
                // The upload goes on only once the alert is there, or nobody is going to show it.
                val end = System.nanoTime() + TimeUnit.SECONDS.toNanos(10)
                while (deletionAlerts() == 0 && System.nanoTime() < end) Thread.yield()
                alerted.complete(deletionAlerts() == 1)
            }
            null
        }

        copyNow(JOB)

        assertEquals(true, runBlocking { alerted.await() })
        assertEquals("Once", 1, deletionAlerts())
    }

    @Test
    fun anUnlinkInTheMiddleOfACopyLeavesNoAlertOfTheCancellation() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        refresh()
        val stop = graph.runControl.open()
        // Every tick at once, so that the progress is published before the unlink however fast the machine is.
        graph.progressWait = { delay(10) }
        val uploading = CompletableDeferred<Unit>()
        val release = CountDownLatch(1)
        server.override = { request ->
            if (request.method == "PATCH") {
                uploading.complete(Unit)
                release.await(10, TimeUnit.SECONDS)
            }
            null
        }

        runBlocking {
            val copy = launch(Dispatchers.IO) { graph.copyNow(JOB, context, stop) }
            uploading.await()
            withTimeout(10_000) { while (notifications().activeNotifications.none { it.tag == null }) delay(10) }
            val unlink = launch(Dispatchers.IO) { graph.linker({ true }, "Phone").unlink(UnlinkMode.Relink) }
            withTimeout(10_000) { stop.requested().first { it != null } }
            release.countDown()
            unlink.join()
            copy.join()
        }

        assertEquals("cancelled", server.runs.single().state)
        // The one of the progress has no tag, and is taken back by the service or the job that hosts the copy.
        assertEquals(emptyList<String>(), notifications().activeNotifications.mapNotNull { it.tag })
    }

    @Test
    fun aRefusedProtocolWhenTheRunIsOpenedAlertsAndTheNextGoodAnswerClearsIt() =
        aRefusedProtocolAlertsOnce { it.method == "POST" && it.requestUrl!!.encodedPath == "/api/backup/runs" }

    @Test
    fun aRefusedProtocolOnABatchAlertsAndTheNextGoodAnswerClearsIt() =
        aRefusedProtocolAlertsOnce { it.requestUrl!!.encodedPath.endsWith("/manifest") }

    @Test
    fun aRefusedProtocolOnAnUploadAlertsAndTheNextGoodAnswerClearsIt() =
        aRefusedProtocolAlertsOnce { it.method == "PATCH" }

    private fun aRefusedProtocolAlertsOnce(refusedOn: (RecordedRequest) -> Boolean) {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        refresh()
        var refusing = true
        server.override = { request ->
            if (refusing && refusedOn(request)) server.problem(426, "protocol_unsupported") else null
        }
        val version = graph.environment.appVersion

        copyNow(JOB)

        assertTrue("No alert: ${server.requests}", alert(AlertKind.ProtocolUnsupported, version) != null)
        // Once: taken away by the user, the next look does not bring it back.
        notifications().cancelAll()
        runBlocking { graph.showAlerts() }
        assertEquals(null, alert(AlertKind.ProtocolUnsupported, version))

        // Another process, and the server takes this app again: what is left to clear is in the store.
        refusing = false
        restartTheProcess()
        copyNow(JOB)

        assertEquals(listOf(JOB), server.completed)
        // No file was given up for the refusal.
        assertEquals(setOf("a.jpg", "b.jpg"), server.uploaded.toSet())
        assertEquals(emptyList<String>(), server.violations)
        assertEquals(false, protocolRefused())
        assertEquals(null, alert(AlertKind.ProtocolUnsupported, version))
    }

    @Test
    fun theSameProcessGoesOnCopyingOnceTheServerTakesTheAppAgain() {
        server.jobs = listOf(server.job(JOB, PHOTOS))
        refresh()
        var refusing = true
        server.override = { request ->
            val protocol = request.requestUrl!!.encodedPath.startsWith("/api/backup/")
            if (refusing && protocol) server.problem(426, "protocol_unsupported") else null
        }
        val version = graph.environment.appVersion
        copyNow(JOB)
        assertTrue("No alert: ${server.requests}", alert(AlertKind.ProtocolUnsupported, version) != null)

        // Still refused: each tick asks for the Jobs once, and nothing else.
        repeat(2) {
            val before = server.requests.size
            runBlocking { graph.jobs.tick() }
            assertEquals(
                listOf("GET /api/backup/device/jobs"),
                server.requests.drop(before).filterNot { "/connect/token" in it },
            )
        }

        refusing = false
        // Asked for from the web meanwhile: the tick that finds the server again has something to run.
        server.jobs = listOf(server.job(JOB, PHOTOS, revision = 2).copy(runRequested = true))
        runBlocking { graph.jobs.tick() }

        assertEquals(false, protocolRefused())
        assertEquals(null, alert(AlertKind.ProtocolUnsupported, version))
        runTheWork()
        assertEquals(listOf(JOB), server.completed)
        assertEquals(setOf("a.jpg", "b.jpg"), server.uploaded.toSet())
        assertEquals(emptyList<String>(), server.violations)
    }

    @Test
    fun aRefusalOfAnOlderVersionOfTheAppIsForgotten() = runBlocking {
        graph.store.transaction {
            putStatusNote(StatusNote("protocolUnsupported", Severity.Error, """{"appVersion":"0.0.1"}""", Instant.now()))
        }

        graph.showAlerts()

        assertEquals(null, alert(AlertKind.ProtocolUnsupported, graph.environment.appVersion))
        assertEquals(false, protocolRefused())
    }

    private fun protocolRefused() = runBlocking {
        graph.store.transaction { statusNotes().any { it.key == "protocolUnsupported" } }
    }

    private fun restartTheProcess() {
        AgentGraph.replaceForTest(context, vault)
        graph = AgentGraph.of(context)
        graph.sourceReaders = { listOf(InMemorySourceReader(files)) }
        graph.appVisible = { false }
    }

    private fun alert(kind: AlertKind, key: String) =
        shadowOf(notifications()).getNotification(AndroidNotifier.tagOf(kind, key), AndroidNotifier.ALERT_NOTIFICATION_ID)

    private fun notifications() = context.getSystemService(NotificationManager::class.java)

    private fun deletionAlerts() =
        notifications().activeNotifications.count { it.tag.orEmpty().startsWith(AlertKind.MassDeletionPending.name) }

    private fun emptyStats() = JSONObject().put("errorsByCode", JSONObject()).put("warningsByCode", JSONObject()).apply {
        listOf(
            "seen", "unchanged", "linked", "uploaded", "uploadedBytes", "linkedBytes", "deleted", "deletionPending",
            "deletionNotFound", "skippedChanging", "notUploaded", "lateCommits",
        ).forEach { put(it, 0) }
    }

    private fun refresh() = runBlocking { graph.jobs.refresh() }

    /** A Job just known is not due until its interval has passed: it is made known two hours ago. */
    private fun makeDue(vararg jobIds: String) = runBlocking {
        graph.jobs.refresh()
        val knownAt = Instant.now().minusSeconds(7200).toString()
        graph.store.transaction { jobIds.forEach { putConfig("scheduler.registeredAt:$it", knownAt) } }
    }

    private fun copyNow(jobId: String) = runBlocking { graph.copyNow(jobId, context, StopController()) }

    private fun index(jobId: String) = runBlocking {
        graph.store.transaction { indexEntries(jobId, "source0", null, 10) }
    }

    private fun startTheTick() {
        graph.ensurePeriodicTick()
        val id = workManager.getWorkInfosForUniqueWork(WorkManagerScheduler.TICK).get().single().id
        driver.setAllConstraintsMet(id)
    }

    /** Lets the next enqueued run start, and waits for it to end. */
    private fun runTheWork(after: WorkInfo? = null): WorkInfo {
        val work = await(WorkManagerScheduler.RUN) { it.state == WorkInfo.State.ENQUEUED && it.id != after?.id }
        driver.setInitialDelayMet(work.id)
        driver.setAllConstraintsMet(work.id)
        return await(WorkManagerScheduler.RUN) { it.id == work.id && it.state.isFinished }
    }

    private fun await(name: String, condition: (WorkInfo) -> Boolean): WorkInfo {
        val end = System.nanoTime() + TimeUnit.SECONDS.toNanos(30)
        while (true) {
            shadowOf(Looper.getMainLooper()).idle()
            val works = workManager.getWorkInfosForUniqueWork(name).get()
            works.firstOrNull(condition)?.let { return it }
            if (System.nanoTime() >= end) {
                org.junit.Assert.fail("$name never was as expected: ${works.map { it.state }} ${server.requests}")
            }
            Thread.yield()
        }
    }

    /** Waits in the middle of the scan until the test lets it go on. */
    private class PausedScan(
        private val inner: SourceReader,
        private val reached: CompletableDeferred<Unit>,
        private val release: CompletableDeferred<Unit>,
    ) : SourceReader by inner {
        override fun enumerate(source: SourceRef): Flow<SourceEntry> = flow {
            reached.complete(Unit)
            release.await()
            emitAll(inner.enumerate(source))
        }

        override fun enumerate(source: SourceRef, descend: (folder: String) -> Boolean) = enumerate(source)
    }

    private companion object {
        const val DEVICE = "device"
        const val JOB = "job"
        const val OTHER = "other"
        const val PHOTOS = "mem-tree://v/DCIM"
    }
}
