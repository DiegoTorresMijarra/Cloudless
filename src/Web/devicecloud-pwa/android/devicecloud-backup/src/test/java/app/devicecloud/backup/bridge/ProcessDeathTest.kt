package app.devicecloud.backup.bridge

import android.app.job.JobParameters
import android.content.Context
import android.os.Looper
import android.os.PersistableBundle
import app.devicecloud.backup.platform.CopyNowStarter
import org.robolectric.Robolectric
import org.robolectric.Shadows.shadowOf
import org.robolectric.util.ReflectionHelpers
import androidx.test.core.app.ApplicationProvider
import androidx.work.Configuration
import androidx.work.WorkManager
import androidx.work.testing.SynchronousExecutor
import androidx.work.testing.WorkManagerTestInitHelper
import app.devicecloud.engine.platform.Deadline
import app.devicecloud.engine.platform.ExecutionContext
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StoredCredential
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.fakes.FakeFileSystem
import app.devicecloud.engine.platform.fakes.InMemoryCredentialStore
import app.devicecloud.engine.platform.fakes.InMemorySourceReader
import app.devicecloud.engine.protocol.v1.DeleteMode
import app.devicecloud.engine.session.UnlinkMode
import java.time.Instant
import java.util.concurrent.CopyOnWriteArrayList
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/**
 * 0243: the process dies in each phase of a run and a new one, over the same state, goes on with it. A death is
 * a slice left hanging for ever: it writes and asks nothing more, and its lease is that of another boot.
 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [29, 33, 36])
class ProcessDeathTest {
    private val context: Context = ApplicationProvider.getApplicationContext()
    private val http = MockWebServer()
    private val server = FakeBackupServer(http, DEVICE)
    private val vault = InMemoryCredentialStore()
    private val files = FakeFileSystem()
    private val dead = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private lateinit var graph: AgentGraph

    @Before
    fun start() {
        WorkManagerTestInitHelper.initializeTestWorkManager(
            context,
            Configuration.Builder().setExecutor(SynchronousExecutor()).build(),
        )
        files.mount("v")
        listOf("a", "b", "d").forEach { write(it) }
        http.dispatcher = server
        http.start()
        server.jobs = listOf(server.job(JOB, PHOTOS).copy(deleteMode = DeleteMode.PROPAGATE))
        runBlocking {
            vault.save(StoredCredential("refresh", DEVICE, listOf(http.url("/").toString()), Instant.now(), confirmed = true))
        }
        boot("first")
        // What the server already holds; then one file goes and another one comes.
        runBlocking {
            graph.jobs.refresh()
            graph.copyNow(JOB, context, StopController())
        }
        assertEquals(listOf(JOB), server.completed)
        files.delete("v", "DCIM/a.jpg")
        write("c")
        makeDue()
        listOf(server.declared, server.deleted, server.uploaded, server.completed, server.offsets).forEach { it.clear() }
    }

    @After
    fun stop() {
        dead.cancel()
        WorkManager.getInstance(context).cancelAllWork().result.get()
        AgentGraph.replaceForTest(null, null)
        http.shutdown()
    }

    @Test
    fun killedWhileScanning() {
        val reached = CompletableDeferred<Unit>()
        graph.sourceReaders = { listOf(HangingScan(InMemorySourceReader(files), reached)) }

        dieAt(reached)

        resumesWithoutDuplicates()
    }

    @Test
    fun killedWithABatchSentAndNotAnswered() {
        dieAt(armLost { it.method == "POST" && it.path!!.endsWith("/manifest") })

        resumesWithoutDuplicates()
    }

    @Test
    fun killedWithThePlanClosedAndNotAnswered() {
        dieAt(armLost { it.path!!.endsWith("/plan/close") })

        resumesWithoutDuplicates()
    }

    @Test
    fun killedDuringAnUploadAt40PerCent() {
        val reached = CompletableDeferred<Unit>()
        server.cut = { it.method == "PATCH" && reached.complete(Unit) }
        dieAt(reached)
        val before = server.requests.size

        resumesWithoutDuplicates()

        // HEAD says where the server is, and only what is missing is sent.
        assertEquals(listOf(0L, SIZE * 2L / 5), server.offsets)
        assertEquals(server.requests.drop(before).toString(), 1, server.requests.drop(before).count { it.startsWith("HEAD /uploads/") })
    }

    @Test
    fun killedWithTheLastChunkSentAndNotAnswered() {
        dieAt(armLost { it.method == "PATCH" })

        resumesWithoutDuplicates()

        assertEquals("nothing is sent twice", listOf(0L), server.offsets)
    }

    @Test
    fun killedWithCompleteNotAnswered() {
        dieAt(armLost { it.path!!.endsWith("/complete") })

        resumesWithoutDuplicates()
    }

    @Test
    fun aRunCancelledFromTheWebWhileDeadIsDroppedUntilTheNextPauta() {
        dieAt(armLost { it.method == "PATCH" })
        server.runs.last().state = "cancelled"
        boot("after")

        slice()

        assertEquals(RunPhase.Cancelled, lastRun().phase)
        assertEquals("no other run is opened", 2, server.runs.size)
        assertEquals(emptyList<LocalRun>(), unfinished())
        assertEquals(emptyList<String>(), server.violations)
    }

    @Test
    @Config(sdk = [36])
    fun theJobTheSystemStartsAgainDoesNotCopyARunCancelledFromTheWeb() {
        val ordered = graph.clock.wallNow()
        val reached = armLost { it.method == "PATCH" }
        dead.launch { graph.copyNow(JOB, context, StopController()) }
        runBlocking { withTimeout(TIMEOUT) { reached.await() } }
        server.runs.last().state = "cancelled"
        server.lost = { false }
        boot("after")

        startAgain(ordered)

        assertEquals("no other run is opened", 2, server.runs.size)
        assertEquals(RunPhase.Cancelled, lastRun().phase)
        assertEquals(emptyList<String>(), server.violations)
    }

    /** The user-initiated job of before, with the extras it was scheduled with. JobParameters has no public constructor. */
    private fun startAgain(ordered: Instant) {
        val unsafe = Class.forName("sun.misc.Unsafe").getDeclaredField("theUnsafe").apply { isAccessible = true }.get(null)
        val params = unsafe.javaClass.getMethod("allocateInstance", Class::class.java)
            .invoke(unsafe, JobParameters::class.java) as JobParameters
        ReflectionHelpers.setField(params, "jobId", 7)
        ReflectionHelpers.setField(
            params,
            "extras",
            PersistableBundle().apply {
                putString(CopyNowStarter.EXTRA_JOB_ID, JOB)
                putLong(CopyNowStarter.EXTRA_ORDERED_AT, ordered.toEpochMilli())
            },
        )
        val service = Robolectric.buildService(CopyNowJobService::class.java).create().get()
        service.onStartJob(params)
        val end = System.nanoTime() + TIMEOUT * 1_000_000
        while (!shadowOf(service).isJobFinished) {
            check(System.nanoTime() < end) { "The job did not finish" }
            shadowOf(Looper.getMainLooper()).idle()
            Thread.yield()
        }
    }

    @Test
    fun aRunTheServerAbandonedWhileDeadIsDroppedAndAnotherOneCopies() {
        dieAt(armLost { it.method == "PATCH" })
        val old = server.runs.last()
        old.state = "abandoned"
        server.lost = { false }
        // What the server answers about a run it has closed: its uploads are gone and it accepts nothing.
        server.override = { request ->
            when {
                request.path!!.startsWith("/uploads/r0") -> server.problem(410, "upload_gone")
                request.path!!.startsWith("/api/backup/runs/${old.id}/") -> server.problem(409, "run_not_active")
                else -> null
            }
        }
        boot("after")

        slice()

        val runs = runBlocking { graph.store.transaction { runs(JOB) } }
        assertEquals(RunPhase.Failed, runs.single { it.serverRunId == old.id }.phase)
        assertEquals(emptyList<LocalRun>(), unfinished())
        assertEquals(emptyList<String>(), server.violations)
    }

    @Test
    fun relinkingDropsTheOpenRun() {
        dieAt(armLost { it.method == "PATCH" })
        boot("after")

        runBlocking { graph.linker({ true }, "Phone").unlink(UnlinkMode.Relink) }

        assertEquals(emptyList<LocalRun>(), unfinished())
        assertEquals("cancelled", server.runs.last().state)
    }

    private fun resumesWithoutDuplicates() {
        server.lost = { false }
        server.cut = { false }
        boot("after")

        slice()

        assertEquals(emptyList<String>(), server.violations)
        assertEquals("one run besides the first copy", 2, server.runs.size)
        assertEquals(listOf("run2:c.jpg"), server.declared)
        assertEquals(listOf("run2:a.jpg"), server.deleted)
        assertEquals(listOf("c.jpg"), server.uploaded)
        assertEquals(listOf(JOB), server.completed)
        assertEquals(RunPhase.Done, lastRun().phase)
        assertEquals(listOf("b.jpg", "c.jpg", "d.jpg"), confirmed())
    }

    /** A process of its own: a new graph over the same database, in [bootId]. */
    private fun boot(bootId: String) {
        AgentGraph.replaceForTest(context, vault)
        graph = AgentGraph.of(context)
        graph.bootId = { bootId }
        graph.sourceReaders = { listOf(InMemorySourceReader(files)) }
        graph.appVisible = { false }
    }

    private fun armLost(which: (RecordedRequest) -> Boolean): CompletableDeferred<Unit> {
        val reached = CompletableDeferred<Unit>()
        server.lost = { request -> which(request) && reached.complete(Unit) }
        return reached
    }

    private fun dieAt(reached: CompletableDeferred<Unit>) {
        dead.launch { graph.slice() }
        runBlocking { withTimeout(TIMEOUT) { reached.await() } }
    }

    private fun slice() = runBlocking { withTimeout(TIMEOUT) { graph.slice() } }

    private suspend fun AgentGraph.slice() {
        val permit = checkNotNull(runGate.tryAcquire(LeaseKind.Worker))
        runSlice.run(permit, Unbounded)
        runGate.release(permit)
    }

    /** The first copy was two hours ago: the pauta of the Job has arrived. */
    private fun makeDue() = runBlocking {
        graph.store.transaction { runs(JOB).forEach { putRun(it.copy(startedAt = it.startedAt.minusSeconds(7200))) } }
    }

    private fun write(name: String) =
        files.write("v", "DCIM/$name.jpg", name.repeat(SIZE).toByteArray(), Instant.parse("2026-01-01T10:00:00Z"))

    private fun lastRun() = runBlocking { graph.store.transaction { runs(JOB).first() } }

    private fun unfinished() = runBlocking { graph.store.transaction { unfinishedRuns() } }

    private fun confirmed() = runBlocking {
        graph.store.transaction { indexEntries(JOB, "source0", null, 10) }
            .filter { it.state == IndexState.Confirmed }.map { it.relativePath }.sorted()
    }

    private object Unbounded : ExecutionContext {
        override val deadline: Deadline? = null
        override val stopSignal = StopController()
        override suspend fun promoteToForeground(progress: RunProgress) = true
        override suspend fun reportProgress(progress: RunProgress) = Unit
    }

    /** Lists the first file of the source and then hangs. */
    private class HangingScan(
        private val inner: SourceReader,
        private val reached: CompletableDeferred<Unit>,
    ) : SourceReader by inner {
        override fun enumerate(source: SourceRef): Flow<SourceEntry> = flow {
            inner.enumerate(source).collect {
                emit(it)
                reached.complete(Unit)
                awaitCancellation()
            }
        }

        override fun enumerate(source: SourceRef, descend: (folder: String) -> Boolean) = enumerate(source)
    }

    private companion object {
        const val DEVICE = "device"
        const val JOB = "job"
        const val PHOTOS = "mem-tree://v/DCIM"
        const val SIZE = 100
        const val TIMEOUT = 20_000L
    }
}
