package app.devicecloud.backup.bridge

import android.content.Context
import android.net.NetworkCapabilities.NET_CAPABILITY_NOT_METERED
import android.os.Looper
import androidx.test.core.app.ApplicationProvider
import androidx.work.Configuration
import androidx.work.WorkInfo
import androidx.work.WorkManager
import androidx.work.testing.SynchronousExecutor
import androidx.work.testing.TestDriver
import androidx.work.testing.TestListenableWorkerBuilder
import androidx.work.testing.WorkManagerTestInitHelper
import app.devicecloud.backup.platform.defaultNetwork
import app.devicecloud.backup.platform.WorkManagerScheduler
import app.devicecloud.engine.schedule.RunConditions
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import java.time.Duration
import java.time.Instant
import java.util.concurrent.atomic.AtomicInteger
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

/**
 * The two works as WorkManager runs them: the real scheduler and workers of the graph, against a server.
 * `work-testing` holds each work until its driver says that its conditions are met.
 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [29, 36])
class AgentWorkManagerTest {
    private val context: Context = ApplicationProvider.getApplicationContext()
    private val server = MockWebServer()
    private val vault = InMemoryCredentialStore()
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
        server.start()
    }

    @After
    fun stop() {
        workManager.cancelAllWork().result.get()
        AgentGraph.replaceForTest(null, null)
        server.shutdown()
    }

    private fun link() = runBlocking {
        val url = server.url("/").toString()
        vault.save(StoredCredential("refresh", DEVICE, listOf(url), Instant.now(), confirmed = true))
    }

    private fun serveJobs(answer: () -> MockResponse) {
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse = when (request.path) {
                "/.well-known/openid-configuration" ->
                    MockResponse().setBody(JSONObject().put("issuer", server.url("/").toString()).toString())
                "/connect/token" -> MockResponse().setBody(
                    JSONObject()
                        .put("access_token", "access").put("refresh_token", "next")
                        .put("expires_in", 3600).put("token_type", "Bearer").put("device_id", DEVICE)
                        .put("dc_owner_user_name", "lucia").put("dc_owner_display_name", "Lucia").toString(),
                )
                "/api/backup/device/jobs" -> answer()
                else -> MockResponse().setResponseCode(404)
            }
        }
    }

    private fun wifiOnlyHourlyJob(): MockResponse {
        val schedule = JSONObject()
            .put("kind", "interval").put("intervalMinutes", 60).put("cron", JSONObject.NULL)
            .put("timeZone", "Europe/Madrid").put("wifiOnly", true).put("chargingOnly", false)
        val job = JSONObject()
            .put("id", JOB).put("name", JOB).put("revision", 1).put("enabled", true)
            .put("deviceRootNodeId", "root").put("deleteMode", "keep").put("schedule", schedule)
            .put("sources", JSONArray()).put("filters", JSONObject.NULL).put("runRequested", false)
        return MockResponse().setBody(
            JSONObject().put("deviceId", DEVICE).put("serverTime", Instant.now().toString())
                .put("jobs", JSONArray().put(job)).put("device", JSONObject.NULL).toString(),
        )
    }

    private fun ranTwoHoursAgo() = runBlocking {
        val at = Instant.now() - Duration.ofHours(2)
        graph.store.transaction {
            putRun(LocalRun("run", JOB, 1, null, "scheduled", RunKind.Normal, RunPhase.Done, "scan", at, at, null, null))
        }
    }

    /**
     * Waits for the one work of [name] to be as [condition] says. The workers run on their own threads and
     * WorkManager posts to the main looper, which is this thread: it is run while waiting.
     */
    private fun await(name: String, condition: (WorkInfo) -> Boolean): WorkInfo {
        val deadline = System.nanoTime() + TIMEOUT.toNanos()
        while (true) {
            shadowOf(Looper.getMainLooper()).idle()
            val works = workManager.getWorkInfosForUniqueWork(name).get()
            works.firstOrNull(condition)?.let { return it }
            if (System.nanoTime() >= deadline) org.junit.Assert.fail(
                "$name never was as expected after ${server.requestCount} requests: ${works.map { listOf(it.state, it.runAttemptCount, it.periodicityInfo, it.nextScheduleTimeMillis) }}",
            )
            Thread.yield()
        }
    }

    private fun startTheTick() {
        graph.ensurePeriodicTick()
        val id = workManager.getWorkInfosForUniqueWork(WorkManagerScheduler.TICK).get().single().id
        driver.setAllConstraintsMet(id)
    }

    @Test
    fun theTickEnqueuesTheRunOfADueJobAndTheRunEndsFreeingTheLease() {
        link()
        serveJobs(::wifiOnlyHourlyJob)
        ranTwoHoursAgo()

        startTheTick()
        val run = await(WorkManagerScheduler.RUN) { it.state == WorkInfo.State.ENQUEUED }
        assertEquals(true, run.constraints.requiredNetworkRequest?.hasCapability(NET_CAPABILITY_NOT_METERED))
        driver.setAllConstraintsMet(run.id)
        val ended = await(WorkManagerScheduler.RUN) { it.state.isFinished }

        assertEquals(WorkInfo.State.SUCCEEDED, ended.state)
        assertEquals(true, runBlocking { graph.runGate.tryAcquire(LeaseKind.Worker) } != null)
    }

    @Test
    fun aRunWithPendingWorkIsFollowedByAnotherWithTheSameConditions() {
        // What the driver says of the constraints has to be true for the slice too, which checks the Device.
        defaultNetwork(NET_CAPABILITY_NOT_METERED)
        link()
        serveJobs(::wifiOnlyHourlyJob)
        ranTwoHoursAgo()
        val slices = AtomicInteger()
        graph.runSlice = RunSlice { _, context ->
            context.reportProgress(RunProgress(JOB, RunPhase.Uploading, 0, null, 0, null))
            if (slices.incrementAndGet() == 1) SliceOutcome.Continue else SliceOutcome.Done
        }

        startTheTick()
        val first = await(WorkManagerScheduler.RUN) { it.state == WorkInfo.State.ENQUEUED }
        driver.setAllConstraintsMet(first.id)
        val next = await(WorkManagerScheduler.RUN) { it.id != first.id && it.state == WorkInfo.State.ENQUEUED }
        assertEquals(true, next.constraints.requiredNetworkRequest?.hasCapability(NET_CAPABILITY_NOT_METERED))
        driver.setAllConstraintsMet(next.id)
        await(WorkManagerScheduler.RUN) { it.id == next.id && it.state.isFinished }

        assertEquals(2, slices.get())
    }

    /** «Copiar ahora» of a Job that is not due: its notification still says which one it is. */
    @Test
    fun aJobThatIsNotDueKeepsItsNameAndAsksForNoConditions() = runBlocking {
        link()
        serveJobs(::wifiOnlyHourlyJob)
        graph.jobs.refresh()

        assertEquals(JobInfo(JOB, RunConditions.NONE), graph.jobs.jobInfo(JOB))
    }

    @Test
    fun theTickIsRetriedWhenTheServerFails() {
        link()
        serveJobs { MockResponse().setResponseCode(503) }

        startTheTick()
        // The test driver keeps the conditions met, so the retried work may already be running again.
        await(WorkManagerScheduler.TICK) { it.runAttemptCount > 0 }

        assertEquals(emptyList<WorkInfo>(), workManager.getWorkInfosForUniqueWork(WorkManagerScheduler.RUN).get())
    }

    @Test
    fun theWorkOfTheTickSucceedsWithoutRequestsWhenTheDeviceIsNotLinked() = runBlocking {
        val result = TestListenableWorkerBuilder<TickWorker>(context).build().doWork()

        assertEquals(androidx.work.ListenableWorker.Result.success() to 0, result to server.requestCount)
    }

    private companion object {
        const val DEVICE = "device"
        const val JOB = "photos"
        val TIMEOUT: Duration = Duration.ofSeconds(30)
    }
}
