package app.devicecloud.backup.bridge

import android.provider.DocumentsContract
import androidx.work.ListenableWorker
import app.devicecloud.backup.platform.LOCAL_AUTHORITY
import app.devicecloud.backup.platform.SafPermissions
import app.devicecloud.backup.platform.SafWorld
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.session.DeviceSession
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.platform.fakes.FakeEngineClock
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import app.devicecloud.engine.platform.fakes.RecordingBackgroundScheduler
import app.devicecloud.engine.schedule.TickResult
import java.time.Duration
import java.time.Instant
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class AgentWorkTest {
    private val server = MockWebServer()
    private val vault = InMemoryCredentialStore()
    private val store = InMemoryEngineStateStore()
    private val clock = FakeEngineClock()

    private val environment = object : AppEnvironment {
        override val appVersion = "0.1.0"
        override val versionCode = 1L
        override val abi = "arm64-v8a"
        override val sdkInt = 36
        override val paths get() = error("Not used by the tick")
        override val processBootId = "boot"
        override val legacyExternalStorage = false
    }

    private var session: DeviceSession? = null

    private suspend fun deviceSession(): DeviceSession? {
        val url = vault.load()?.serverUrls?.single() ?: return null
        return session ?: DeviceSession(
            ServerAddresses(url, allowLoopbackHttp = true), AgentIdentity("0.1.0", "arm64-v8a"), vault, store, clock,
        ).also { session = it }
    }

    private val ticks = JobTicks(
        vault,
        store,
        clock,
        environment,
        ::deviceSession,
        { RecordingBackgroundScheduler() },
    )

    @After
    fun stop() = server.shutdown()

    @Test
    fun aDeviceThatIsNotLinkedDoesNothing() = runBlocking {
        server.start()

        assertEquals(TickResult.Done to TickResult.Done, ticks.tick() to ticks.refresh())
        assertEquals(0, server.requestCount)
    }

    @Test
    fun aLinkedDeviceAsksItsServerAndRetriesWhenItFails() = runBlocking {
        repeat(10) { server.enqueue(MockResponse().setResponseCode(503)) }
        server.start()
        val url = server.url("/").toString()
        vault.save(StoredCredential("refresh", "device", listOf(url), Instant.EPOCH, confirmed = true))

        assertEquals(TickResult.Retry, ticks.tick())
        assertTrue("the server was not asked", server.requestCount > 0)
    }

    private val world = SafWorld()

    private fun tree(id: String) = DocumentsContract.buildTreeDocumentUri(LOCAL_AUTHORITY, id)

    private fun persisted() =
        world.context.contentResolver.persistedUriPermissions.map { it.uri.toString() }.toSet()

    /** A linked Device with a Job on DCIM, and permissions for DCIM and for a folder that no Job uses. */
    private fun linkedWithAnOrphan(): FakeBackupServer {
        val fake = FakeBackupServer(server, "device")
        fake.jobs = listOf(fake.job("job", tree("primary:DCIM").toString()))
        server.dispatcher = fake
        server.start()
        val url = server.url("/").toString()
        runBlocking { vault.save(StoredCredential("refresh", "device", listOf(url), Instant.EPOCH, confirmed = true)) }
        SafPermissions(world.context).run {
            take(tree("primary:DCIM"))
            take(tree("primary:Old"))
        }
        return fake
    }

    private fun refreshAfter(age: Duration): TickResult = runBlocking {
        clock.setWall(Instant.now().plus(age))
        ticks.refreshAndTidy(SafPermissions(world.context))
    }

    @Test
    fun aRefreshReleasesTheOldPermissionsThatNoSourceUses() {
        linkedWithAnOrphan()

        assertEquals(TickResult.Done, refreshAfter(Duration.ofHours(25)))
        assertEquals(setOf(tree("primary:DCIM").toString()), persisted())
    }

    @Test
    fun aPermissionOfTheLastDayMayBeAChoiceNotSavedYet() {
        linkedWithAnOrphan()

        refreshAfter(Duration.ofHours(23))

        assertEquals(setOf(tree("primary:DCIM").toString(), tree("primary:Old").toString()), persisted())
    }

    @Test
    fun aRefreshThatFailsReleasesNothing() {
        linkedWithAnOrphan().override = { request ->
            MockResponse().setResponseCode(503).takeIf { request.path!!.contains("/jobs") }
        }

        assertEquals(TickResult.Retry, refreshAfter(Duration.ofHours(25)))
        assertEquals(setOf(tree("primary:DCIM").toString(), tree("primary:Old").toString()), persisted())
    }

    @Test
    fun aDeviceThatIsNotLinkedReleasesNothing() {
        server.start()
        SafPermissions(world.context).take(tree("primary:Old"))

        refreshAfter(Duration.ofHours(25))

        assertEquals(setOf(tree("primary:Old").toString()), persisted())
    }

    @Test
    fun onlyAFailureOfTheNetworkIsRetried() = assertEquals(
        listOf(ListenableWorker.Result.success(), ListenableWorker.Result.retry()),
        listOf(workResult(retry = false, attempt = 0), workResult(retry = true, attempt = 0)),
    )

    @Test
    fun theRunWorkEndsWithoutDoingAnythingWhenTheLeaseIsTaken() = runBlocking {
        val gate = RunGate(store, clock, environment.processBootId)
        gate.tryAcquire(LeaseKind.UserInitiated)
        var ran = false

        val result = runSlice(gate) { ran = true }

        assertEquals(ListenableWorker.Result.success() to false, result to ran)
    }

    @Test
    fun theRunWorkHoldsTheLeaseOnlyWhileItsSliceRuns() = runBlocking {
        val gate = RunGate(store, clock, environment.processBootId)
        var held: Boolean? = null

        val result = runSlice(gate) { held = gate.tryAcquire(LeaseKind.Worker) == null }

        assertEquals(ListenableWorker.Result.success() to true, result to held)
        assertTrue("the lease was not released", gate.tryAcquire(LeaseKind.Worker) != null)
    }
}
