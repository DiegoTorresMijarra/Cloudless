package app.devicecloud.backup.bridge

import android.app.NotificationManager
import android.app.job.JobScheduler
import android.content.Context
import androidx.test.core.app.ApplicationProvider
import androidx.work.Configuration
import androidx.work.WorkInfo
import androidx.work.WorkManager
import androidx.work.testing.SynchronousExecutor
import androidx.work.testing.WorkManagerTestInitHelper
import app.devicecloud.backup.platform.WorkManagerScheduler
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.JobCopy
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.RunRequest
import app.devicecloud.engine.platform.RunRequestReason
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentSchedule
import app.devicecloud.engine.protocol.v1.DeleteMode
import app.devicecloud.engine.protocol.v1.ScheduleKind
import app.devicecloud.engine.session.SessionState
import app.devicecloud.engine.session.UnlinkMode
import java.io.IOException
import java.time.Duration
import java.time.Instant
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.job
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.withTimeoutOrNull
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** Unlinking and linking another account with the graph, the sessions and the SQLite state of the app. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [36])
class AgentLinkTest {
    /** Fails to save the credential of one Device, for as long as [failFor] names it. */
    private class FailingVault(private val real: CredentialStore = InMemoryCredentialStore()) : CredentialStore {
        @Volatile var failFor: String? = null

        override suspend fun load() = real.load()

        override suspend fun save(credential: StoredCredential) {
            if (credential.deviceId == failFor) throw IOException("The credential could not be written")
            real.save(credential)
        }

        override suspend fun delete() = real.delete()
    }

    private val context: Context = ApplicationProvider.getApplicationContext()
    private val server = MockWebServer()
    private val vault = FailingVault()
    private val jobRequests = CopyOnWriteArrayList<String>()

    /** While set, the next query of the Jobs is answered only when the latch opens. */
    @Volatile private var holdJobs: CountDownLatch? = null
    @Volatile private var jobsArrived = CountDownLatch(1)
    @Volatile private var served = JSONArray()
    @Volatile private var holdUnlink: CountDownLatch? = null
    private val unlinkArrived = CountDownLatch(1)
    /** The cancellations of Runs: the id, the body and whether the Device still had its credential. */
    private val cancels = CopyOnWriteArrayList<Triple<String, String, Boolean>>()
    @Volatile private var holdCancel: CountDownLatch? = null
    @Volatile private var revoked = false
    private lateinit var graph: AgentGraph

    @Before
    fun start() {
        WorkManagerTestInitHelper.initializeTestWorkManager(
            context,
            Configuration.Builder().setExecutor(SynchronousExecutor()).build(),
        )
        AgentGraph.replaceForTest(context, vault)
        graph = AgentGraph.of(context)
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest) = answer(request)
        }
        server.start()
        runBlocking {
            val url = server.url("/").toString()
            graph.store.transaction { putConfig("serverUrls", JSONArray(listOf(url)).toString()) }
            vault.save(StoredCredential("refresh-A", DEVICE_A, listOf(url), Instant.now(), confirmed = true))
        }
    }

    @After
    fun stop() {
        // A query left in flight would retry against the closed server for minutes, holding up the next test.
        runBlocking { graph.processScope.coroutineContext.job.children.toList().joinAll() }
        WorkManager.getInstance(context).cancelAllWork().result.get()
        AgentGraph.replaceForTest(null, null)
        server.shutdown()
    }

    private fun answer(request: RecordedRequest): MockResponse = when (request.path) {
        "/.well-known/openid-configuration" ->
            MockResponse().setBody(JSONObject().put("issuer", server.url("/").toString()).toString())
        // The code and the refresh token say whose they are.
        "/connect/token" -> if (revoked) {
            MockResponse().setResponseCode(400).setBody("""{"error":"invalid_grant"}""")
        } else {
            tokens(if (request.body.readUtf8().contains(Regex("(link_code|refresh_token)=[^&]*B"))) "B" else "A")
        }
        "/api/backup/device/jobs" -> {
            val account = request.getHeader("Authorization").orEmpty().substringAfterLast('-')
            jobRequests += account
            holdJobs?.let { held ->
                holdJobs = null
                jobsArrived.countDown()
                held.await(HELD.seconds, TimeUnit.SECONDS)
            }
            MockResponse().setBody(
                JSONObject().put("deviceId", "device-$account").put("serverTime", Instant.now().toString())
                    .put("jobs", served).put("device", JSONObject.NULL).toString(),
            )
        }
        "/api/devices/me/unlink" -> {
            holdUnlink?.let { held ->
                holdUnlink = null
                unlinkArrived.countDown()
                held.await(HELD.seconds, TimeUnit.SECONDS)
            }
            MockResponse().setResponseCode(204)
        }
        else -> cancel(request) ?: MockResponse().setResponseCode(404)
    }

    private fun cancel(request: RecordedRequest): MockResponse? {
        val run = CANCEL.matchEntire(request.path.orEmpty())?.groupValues?.get(1) ?: return null
        cancels += Triple(run, request.body.readUtf8(), runBlocking { vault.load() } != null)
        holdCancel?.await(HELD.seconds, TimeUnit.SECONDS)
        return MockResponse().setResponseCode(204)
    }

    /** A Run the server has open and nobody is executing: what is left after a slice that ended or died. */
    private suspend fun openRun(serverRunId: String = "run-1") = graph.store.transaction {
        putRun(
            LocalRun(
                "local-1", "job", 1, serverRunId, "scheduled", RunKind.Normal, RunPhase.Planning, "scan", Instant.now(),
                null, null, null,
            ),
        )
    }

    private fun tokens(account: String) = MockResponse().setBody(
        JSONObject()
            .put("access_token", "access-$account").put("refresh_token", "next-$account")
            .put("expires_in", 3600).put("token_type", "Bearer").put("device_id", "device-$account")
            .put("dc_owner_user_name", account).put("dc_owner_display_name", account).toString(),
    )

    /** A "copy now" whose Run goes on until it is told to stop; answers why it was. */
    private fun CoroutineScope.liveCopy(running: CompletableDeferred<StopReason>, leave: CompletableDeferred<Unit>): Job {
        val started = CountDownLatch(1)
        graph.runSlice = RunSlice { _, run ->
            started.countDown()
            running.complete(run.stopSignal.requested().first { it != null }!!)
            leave.await()
            SliceOutcome.Continue
        }
        val copy = launch(Dispatchers.Default) { graph.copyNow("job", context, graph.runControl.open()) }
        assertTrue("The copy never started", started.await(UNLINK_LIMIT.seconds, TimeUnit.SECONDS))
        return copy
    }

    private fun runWorks() =
        WorkManager.getInstance(context).getWorkInfosForUniqueWork(WorkManagerScheduler.RUN).get()

    @Test
    fun anUnlinkStopsTheLiveRunAndWaitsForItToLeave() = runBlocking {
        val told = CompletableDeferred<StopReason>()
        val leave = CompletableDeferred<Unit>()
        val copy = liveCopy(told, leave)

        val unlinking = launch(Dispatchers.Default) { linker().unlink(UnlinkMode.Local) }

        assertEquals(StopReason.Unlinked, withTimeoutOrNull(UNLINK_LIMIT.toMillis()) { told.await() })
        assertNull("Unlinked with the Run still there", withTimeoutOrNull(SETTLE.toMillis()) { unlinking.join() })
        assertEquals(DEVICE_A to true, stored())

        leave.complete(Unit)
        unlinking.join()
        copy.join()
        assertNull(stored())
        assertEquals(emptyList<Any>(), runWorks())
    }

    @Test
    fun anUnlinkCancelsTheOpenRunsOnTheServerWhileItStillHasTheCredential() = runBlocking {
        for (mode in listOf(UnlinkMode.Relink, UnlinkMode.Revoke)) {
            cancels.clear()
            vault.save(StoredCredential("refresh-A", DEVICE_A, listOf(server.url("/").toString()), Instant.now(), confirmed = true))
            openRun()

            linker().unlink(mode)

            assertEquals("$mode", listOf("run-1"), cancels.map { it.first })
            val body = JSONObject(cancels.single().second)
            assertEquals("$mode", false, body.getBoolean("failed"))
            assertEquals("$mode", "user_stopped", body.getString("reason"))
            assertTrue("$mode: cancelled without the credential", cancels.single().third)
            assertNull("$mode", stored())
        }
    }

    @Test
    fun aLocalUnlinkAsksNothingOfTheServer() = runBlocking {
        openRun()

        linker().unlink(UnlinkMode.Local)

        assertEquals(emptyList<Any>(), cancels.toList())
        assertNull(stored())
    }

    @Test
    fun aCancellationThatGetsNoAnswerDoesNotHoldTheUnlink() = runBlocking {
        graph.cancelWait = SHORT_WAIT
        val held = CountDownLatch(1)
        holdCancel = held
        openRun()

        val unlinked = withTimeoutOrNull(UNLINK_LIMIT.toMillis()) { linker().unlink(UnlinkMode.Relink) }
        held.countDown()

        assertNotNull("The unlink waited for the cancellation", unlinked)
        assertEquals(1, cancels.size)
        assertNull(stored())
    }

    @Test
    fun anUnlinkThatCannotStopTheRunUnlinksNothing() = runBlocking {
        graph.unlinkWait = SHORT_WAIT
        val leave = CompletableDeferred<Unit>()
        val copy = liveCopy(CompletableDeferred(), leave)

        val refused = runCatching { linker().unlink(UnlinkMode.Local) }.exceptionOrNull()

        assertTrue("Unlinked under a live Run: $refused", refused is BridgeError)
        assertEquals("run_in_progress", (refused as BridgeError).code)
        assertEquals(DEVICE_A to true, stored())
        leave.complete(Unit)
        copy.join()
        // The gate is open again.
        assertNotNull(graph.runGate.tryAcquire(LeaseKind.Worker))
        Unit
    }

    @Test
    fun aCopyAskedWhileUnlinkingDoesNotRun() = runBlocking {
        val held = CountDownLatch(1)
        holdUnlink = held
        var slices = 0
        graph.runSlice = RunSlice { _, _ -> slices++; SliceOutcome.Done }
        val unlinking = launch(Dispatchers.Default) { linker().unlink(UnlinkMode.Relink) }
        assertTrue("The server was never told", unlinkArrived.await(UNLINK_LIMIT.seconds, TimeUnit.SECONDS))

        graph.copyNow("job", context, graph.runControl.open())
        held.countDown()
        unlinking.join()

        assertEquals("A Run started during the unlink", 0, slices)
        assertEquals(emptyList<Any>(), graph.store.transaction { pendingUserRuns() })
    }

    @Test
    fun anUnlinkTakesBackTheCopiesTheSystemHasNotStarted() = runBlocking {
        graph.background.enqueueUserInitiatedRun(RunRequest("job", RunRequestReason.UserInitiated, true, true))
        assertEquals(1, waitingCopies())

        linker().unlink(UnlinkMode.Local)

        assertEquals(0, waitingCopies())
    }

    private fun waitingCopies() = context.getSystemService(JobScheduler::class.java).allPendingJobs
        .count { it.service.className == CopyNowJobService::class.java.name }

    @Test
    fun linkingAgainWaitsForTheLiveRunBeforeSpendingTheCode() = runBlocking {
        graph.store.transaction { putConfig("session.phase", "relink_required") }
        vault.delete()
        graph.unlinkWait = SHORT_WAIT
        val told = CompletableDeferred<StopReason>()
        val leave = CompletableDeferred<Unit>()
        val copy = liveCopy(told, leave)

        val refused = runCatching { linker().link("CODE-B", "Phone") }.exceptionOrNull()

        assertEquals("run_in_progress", (refused as? BridgeError)?.code)
        assertNull("The code was spent under a live Run", stored())
        assertEquals(StopReason.Unlinked, told.await())

        // Again, and this time the Run leaves.
        graph.unlinkWait = Duration.ofSeconds(UNLINK_LIMIT.seconds)
        val linking = launch(Dispatchers.Default) { linker().link("CODE-B", "Phone") }
        assertNull("Linked with the Run still there", withTimeoutOrNull(SETTLE.toMillis()) { linking.join() })
        assertNull(stored())
        leave.complete(Unit)
        linking.join()
        copy.join()

        assertEquals(DEVICE_B to true, stored())
    }

    private fun linker() = graph.linker({ true }, "Phone")

    private suspend fun stored() = vault.load()?.let { it.deviceId to it.confirmed }

    @Test
    fun aTickThatFindsTheLinkRevokedAlerts() = runBlocking {
        revoked = true

        runCatching { graph.jobs.tick() }

        assertEquals(listOf("RelinkRequired:device"), shownAlerts())
    }

    @Test
    fun unlinkingTakesTheAlertsOfTheAccountBack() = runBlocking {
        graph.store.transaction {
            replaceJobs(listOf(JobCopy("job", 1, true, """{"name":"Fotos"}""", Instant.now())))
            putRun(
                LocalRun(
                    "run", "job", 1, null, "scheduled", RunKind.Normal, RunPhase.Failed, "scan", Instant.now(),
                    Instant.now(), "quota_exceeded", null,
                ),
            )
        }
        graph.alerts.evaluate()
        assertEquals(listOf("RunFailed:job"), shownAlerts())

        linker().unlink(UnlinkMode.Local)

        assertEquals(emptyList<String>(), shownAlerts())
    }

    private fun shownAlerts() =
        context.getSystemService(NotificationManager::class.java).activeNotifications.map { it.tag }

    @Test
    fun theBridgeKnowsThatATickCouldNotSaveTheCredential() = runBlocking {
        vault.failFor = DEVICE_A
        runCatching { graph.jobs.refresh() }

        assertEquals(SessionState.CredentialNotPersisted.wire(), graph.statusReport().read().getString("credentialState"))
    }

    @Test
    fun theRetryOfAnUnlinkedAccountNeverReplacesTheCredentialOfTheNextOne() = runBlocking {
        vault.failFor = DEVICE_A
        runCatching { graph.jobs.refresh() }
        linker().unlink(UnlinkMode.Local)
        linker().link("CODE-B", "Phone")
        assertEquals(DEVICE_B to true, stored())

        vault.failFor = null

        // A retry that survived comes at 1, 3 or 7 seconds: the wait is for something that must not happen.
        val deadline = System.nanoTime() + RETRY_WINDOW.toNanos()
        while (vault.load()?.deviceId == DEVICE_B && System.nanoTime() < deadline) Thread.yield()
        assertEquals(DEVICE_B to true, stored())
    }

    @Test
    fun theJobsOfTheNextAccountAreAskedWithItsOwnToken() = runBlocking {
        graph.jobs.refresh()
        linker().unlink(UnlinkMode.Local)
        jobRequests.clear()
        linker().link("CODE-B", "Phone")

        graph.jobs.refresh()

        assertFalse("Jobs were asked with the token of the unlinked account: $jobRequests", "A" in jobRequests)
        assertEquals(DEVICE_B, graph.store.transaction { config("scheduler.deviceId") })
    }

    @Test
    fun aQueryInFlightWritesNothingAfterTheUnlink() = runBlocking {
        graph.jobs.refresh()
        served = JSONArray().put(requestedJob())
        val answer = CountDownLatch(1)
        holdJobs = answer
        val query = launch(Dispatchers.Default) { graph.jobs.refresh() }
        check(jobsArrived.await(HELD.seconds, TimeUnit.SECONDS)) { "The query did not reach the server" }

        val unlinking = launch(Dispatchers.Default) { linker().unlink(UnlinkMode.Local) }
        // The unlink may wait for the query: the answer leaves once it ends or has had time to.
        withTimeoutOrNull(UNLINK_HEAD_START.toMillis()) { unlinking.join() }
        answer.countDown()
        joinAll(query, unlinking)

        assertEquals(emptyList<String>(), graph.store.transaction { jobs().map { it.jobId } })
        val runs = WorkManager.getInstance(context).getWorkInfosForUniqueWork(WorkManagerScheduler.RUN).get()
        assertEquals(emptyList<Any>(), runs.filterNot { it.state.isFinished })
    }

    @Test
    fun anUnlinkCancelsTheWorks() = runBlocking {
        graph.ensurePeriodicTick()
        // Delayed, so that it is still waiting when the unlink comes.
        graph.background.enqueueRun(
            RunRequest(null, RunRequestReason.Continuation, false, false, Duration.ofHours(1)),
        )

        linker().unlink(UnlinkMode.Local)

        val works = WorkManager.getInstance(context)
        val states = listOf(WorkManagerScheduler.TICK, WorkManagerScheduler.RUN)
            .flatMap { works.getWorkInfosForUniqueWork(it).get() }.map { it.state }
        assertEquals(listOf(WorkInfo.State.CANCELLED, WorkInfo.State.CANCELLED), states)
    }

    @Test
    fun noDialogOfTheLinkOpensOverTheOneOfTheServer() = runBlocking {
        val asked = CompletableDeferred<Unit>()
        val reply = CompletableDeferred<Boolean>()
        val configuring = launch(Dispatchers.Default) {
            runCatching { graph.configurator { asked.complete(Unit); reply.await() }.configure(serverUrl(), null) }
        }
        withTimeout(HELD.toMillis()) { asked.await() }
        var stacked = false

        val second = runCatching { graph.linker({ stacked = true; false }, "Phone").unlink(UnlinkMode.Local) }
        reply.complete(false)
        configuring.join()

        assertFalse("A second dialog was shown", stacked)
        assertEquals("cancelled_by_user", (second.exceptionOrNull() as? BridgeError)?.code)
    }

    @Test
    fun noDialogOfTheServerOpensOverTheOneOfTheLink() = runBlocking {
        val asked = CompletableDeferred<Unit>()
        val reply = CompletableDeferred<Boolean>()
        val unlinking = launch(Dispatchers.Default) {
            runCatching { graph.linker({ asked.complete(Unit); reply.await() }, "Phone").unlink(UnlinkMode.Local) }
        }
        withTimeout(HELD.toMillis()) { asked.await() }
        var stacked = false

        val second = runCatching { graph.configurator { stacked = true; false }.configure(serverUrl(), null) }
        reply.complete(false)
        unlinking.join()

        assertFalse("A second dialog was shown", stacked)
        assertEquals("cancelled_by_user", (second.exceptionOrNull() as? BridgeError)?.code)
    }

    @Test
    fun anUnlinkDoesNotWaitForTheNetworkOfAQueryInFlight() = runBlocking {
        graph.jobs.refresh()
        val answer = CountDownLatch(1)
        holdJobs = answer
        val query = launch(Dispatchers.Default) { graph.jobs.refresh() }
        check(jobsArrived.await(HELD.seconds, TimeUnit.SECONDS)) { "The query did not reach the server" }

        val unlinking = launch(Dispatchers.Default) { linker().unlink(UnlinkMode.Local) }
        val ended = withTimeoutOrNull(UNLINK_LIMIT.toMillis()) { unlinking.join() }
        answer.countDown()
        joinAll(query, unlinking)

        assertNotNull("The unlink waited for the answer of the Jobs", ended)
    }

    private fun serverUrl() = server.url("/").toString()

    private fun requestedJob() = AgentJob(
        "job", "job", 1, true, "root", DeleteMode.entries.first(),
        AgentSchedule(ScheduleKind.INTERVAL, 60, null, "Europe/Madrid", false, false),
        emptyList(), null, true,
    ).toJson()

    private companion object {
        val CANCEL = Regex("/api/backup/runs/([^/]+)/cancel")
        val HELD: Duration = Duration.ofSeconds(20)
        val SETTLE: Duration = Duration.ofSeconds(1)
        val SHORT_WAIT: Duration = Duration.ofSeconds(1)
        val UNLINK_HEAD_START: Duration = Duration.ofSeconds(2)
        val UNLINK_LIMIT: Duration = Duration.ofSeconds(10)
        const val DEVICE_A = "device-A"
        const val DEVICE_B = "device-B"
        val RETRY_WINDOW: Duration = Duration.ofSeconds(8)
    }
}
