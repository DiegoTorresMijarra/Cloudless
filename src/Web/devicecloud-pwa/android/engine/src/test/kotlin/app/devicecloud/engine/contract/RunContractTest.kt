package app.devicecloud.engine.contract

import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.tus.UploadRequest
import app.devicecloud.engine.tus.UploadOutcome
import app.devicecloud.engine.run.FileUploader
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.platform.fakes.FakeDeviceConditions
import app.devicecloud.engine.platform.fakes.InMemorySourceReader
import app.devicecloud.engine.platform.fakes.RecordingBackgroundScheduler
import app.devicecloud.engine.protocol.HttpBackupProtocolClient
import app.devicecloud.engine.protocol.JobsResult
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.CancelRunRequest
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.protocol.v1.RunState
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.run.RunExecutor
import app.devicecloud.engine.run.RunOutcome
import app.devicecloud.engine.scan.DeletionDetector
import app.devicecloud.engine.scan.ScanWorld
import app.devicecloud.engine.scan.SourceScanner
import app.devicecloud.engine.schedule.Scheduler
import app.devicecloud.engine.session.SessionState
import app.devicecloud.engine.tus.BandwidthLimiter
import app.devicecloud.engine.tus.TusUploader
import app.devicecloud.engine.tus.UploadSource
import java.io.FilterInputStream
import java.io.IOException
import java.util.UUID
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

private const val RUN_CHUNK = 128 * 1024

/** A whole Run, uploads and completion included, against the real server. */
class RunContractTest {
    private val channel = HttpChannel(
        ServerAddresses(RealServer.url, allowLoopbackHttp = true),
        AgentIdentity("0.1.0", "x86_64"),
        RealServer.session,
    )
    private val protocol = HttpBackupProtocolClient(channel)
    private var world = ScanWorld()
    private val limiter = BandwidthLimiter()
    private val tus = TusUploader(channel, limiter, chunkMaxBytes = RUN_CHUNK.toLong())

    /** The path and the offset of every read of content, in order. */
    private val reads = mutableListOf<Pair<String, Long>>()

    private val requests = mutableListOf<UploadRequest>()

    /** Runs before each upload. */
    private var beforeUpload: () -> Unit = {}

    /** Asks to stop while the second chunk of this path is being read. */
    private var stopIn: String? = null

    @After
    fun cancelOpenRuns() {
        runBlocking { world.store.transaction { unfinishedRuns() } }.mapNotNull { it.serverRunId }
            .forEach { runCatching { protocol.cancel(it, CancelRunRequest(failed = false, reason = null)) } }
    }

    @Test
    fun `Runs upload new files, resume a cut upload, skip the unchanged ones and report the deleted ones`() {
        val sourceName = "docs-${UUID.randomUUID()}"
        val jobId = RealServer.createJob("run-$sourceName", sourceName)
        val served = (protocol.getJobs(null) as JobsResult.Modified).value.jobs.single { it.id == jobId }
        val folder = InMemorySourceReader.folder("primary", world.folder)
        val job = served.copy(sources = listOf(AgentJobSource(sourceName, folder.clientPath, null)))
        val limits = protocol.getProtocol().limits.copy(maxConcurrentUploads = 1)
        // New bytes every time: known content would be linked instead of uploaded.
        val big = "${UUID.randomUUID()}".repeat(3 * RUN_CHUNK / 36)
        world.write("a", "a-${UUID.randomUUID()}")
        world.write("big", big)
        world.write("c", "c-${UUID.randomUUID()}")

        stopIn = "big"
        assertEquals(RunOutcome.Stopped, run(job, limits))
        assertTrue(state(jobId, sourceName, "big") != IndexState.Confirmed)
        val open = runBlocking { world.store.transaction { unfinishedRuns() } }.single()

        stopIn = null
        reads.clear()
        world.stop = StopController()
        val first = completed(run(job, limits))

        assertEquals(open.serverRunId, first.run.serverRunId)
        assertEquals(RunState.COMPLETED, first.report.state)
        assertTrue("$reads", reads.first { it.first == "big" }.second >= RUN_CHUNK)
        assertTrue("$reads", reads.none { it.first == "a" })
        listOf("a", "big", "c").forEach { assertEquals(it, IndexState.Confirmed, state(jobId, sourceName, it)) }

        reads.clear()
        val second = completed(run(job, limits))

        assertEquals(RunState.COMPLETED, second.report.state)
        assertEquals(emptyList<Pair<String, Long>>(), reads)

        world.files.delete("primary", "${world.folder}/c")
        world.write("d", "d-${UUID.randomUUID()}")
        val third = completed(run(job, limits))

        assertEquals(RunState.COMPLETED, third.report.state)
        assertEquals(listOf("d"), reads.map { it.first }.distinct())
        assertEquals(null, state(jobId, sourceName, "c"))
        assertEquals(IndexState.Confirmed, state(jobId, sourceName, "d"))
    }

    private fun newJob(): Pair<AgentJob, String> {
        val sourceName = "docs-${UUID.randomUUID()}"
        val jobId = RealServer.createJob("run-$sourceName", sourceName)
        val served = (protocol.getJobs(null) as JobsResult.Modified).value.jobs.single { it.id == jobId }
        val folder = InMemorySourceReader.folder("primary", world.folder)
        return served.copy(sources = listOf(AgentJobSource(sourceName, folder.clientPath, null))) to sourceName
    }

    private fun oneAtATime() = protocol.getProtocol().limits.copy(maxConcurrentUploads = 1)

    @Test
    fun `a quota that refuses one upload does not stop the Run`() {
        val (job, sourceName) = newJob()
        listOf("a", "b", "c").forEach { world.write(it, "$it-${UUID.randomUUID()}") }
        val planned = "a-".length + 36L
        // The reservation of the plan covers what was planned whatever the quota: "a" grows before it is sent, so that its
        // new content, asked for again, is the one the quota refuses.
        beforeUpload = {
            val request = requests.last()
            if (request.nodePath == "$sourceName/a") {
                if (request.size == planned) {
                    world.write("a", "a-${UUID.randomUUID()}-${UUID.randomUUID()}", world.t0.plusSeconds(60))
                } else {
                    RealServer.setOwnerQuota(1)
                }
            } else {
                RealServer.setOwnerQuota(null)
            }
        }

        val outcome = try {
            run(job, oneAtATime())
        } finally {
            RealServer.setOwnerQuota(null)
        }

        completed(outcome)
        assertEquals(listOf("b", "c"), listOf("a", "b", "c").filter { state(job.id, sourceName, it) == IndexState.Confirmed })
    }

    @Test
    fun `files gone after the plan leave no upload open behind`() {
        val (job, sourceName) = newJob()
        val names = List(20) { "f%02d".format(it) }
        names.forEach { world.write(it, "$it-${UUID.randomUUID()}") }
        beforeUpload = {
            beforeUpload = {}
            names.take(8).forEach { world.files.delete("primary", "${world.folder}/$it") }
        }

        var outcome = run(job, oneAtATime())
        repeat(2) { if (outcome !is RunOutcome.Completed) outcome = run(job, oneAtATime()) }

        assertEquals(
            emptyList<String>(),
            names.drop(8).filter { state(job.id, sourceName, it) != IndexState.Confirmed },
        )
        completed(outcome)
    }

    @Test
    fun `an abandoned upload is no longer open in the server`() {
        val (job, _) = newJob()
        world.write("big", "${UUID.randomUUID()}".repeat(3 * RUN_CHUNK / 36))
        stopIn = "big"
        assertEquals(RunOutcome.Stopped, run(job, oneAtATime()))
        val request = requests.single()
        assertEquals("receiving", protocol.getUpload(request.uploadId).state)

        // Without its location, as an adopted upload.
        tus.abandon(request.copy(location = null), StopController())

        assertEquals("ready", protocol.getUpload(request.uploadId).state)
    }

    @Test
    fun `an adopted upload committed meanwhile does not confirm the content the file has now`() {
        val (job, sourceName) = newJob()
        val original = "${UUID.randomUUID()}"
        world.write("doc", original)
        beforeUpload = { throw IOException("the network is lost") }
        val first = run(job, oneAtATime())
        assertTrue("$first", first is RunOutcome.Interrupted)

        // The local Run is lost, and the file is not the one that was planned any more.
        world = ScanWorld()
        world.write("doc", "${UUID.randomUUID()}", world.t0.plusSeconds(60))
        beforeUpload = {
            beforeUpload = {}
            // Committed between the list of pending uploads and this one.
            tus.upload(requests.last().copy(mtime = world.t0), bytes(original.toByteArray()))
        }
        completed(run(job, oneAtATime()))

        assertEquals(IndexState.Pending, state(job.id, sourceName, "doc"))
        completed(run(job, oneAtATime()))
        assertEquals(IndexState.Confirmed, state(job.id, sourceName, "doc"))
    }

    private fun bytes(content: ByteArray) =
        UploadSource { offset -> content.inputStream().apply { skip(offset) } }

    private fun run(job: AgentJob, limits: ProtocolLimits): RunOutcome {
        val executor = RunExecutor(
            protocol,
            world.gate,
            SourceScanner(world.gate, world.clock, world.engine(), world.settings),
            DeletionDetector(world.gate, world.settings),
            Scheduler(
                world.store,
                world.clock,
                { JobsResult.NotModified(it ?: "") },
                { SessionState.Active },
                RecordingBackgroundScheduler(),
                "1.0.0",
            ),
            world.clock,
            world.stop,
            { world.reader },
            FakeDeviceConditions(),
            object : FileUploader {
                override fun upload(
                    request: UploadRequest,
                    source: UploadSource,
                    stop: StopSignal,
                    onLocation: (String) -> Unit,
                ): UploadOutcome {
                    requests += request
                    beforeUpload()
                    return tus.upload(request, watched(request.nodePath.substringAfter('/'), source), stop, onLocation)
                }

                override fun abandon(request: UploadRequest, stop: StopSignal) = tus.abandon(request, stop)
            },
            limiter,
            world.settings,
            { UUID.randomUUID().toString() },
            {},
            { awaitCancellation() },
        )
        return runBlocking { world.withPermit { executor.run(job, RunTrigger.MANUAL, limits, it) } }
    }

    private fun watched(path: String, source: UploadSource) = UploadSource { offset ->
        reads += path to offset
        var position = offset
        object : FilterInputStream(source.open(offset)) {
            override fun read(b: ByteArray, off: Int, len: Int): Int = super.read(b, off, len).also {
                if (it > 0) position += it
                if (path == stopIn && position > RUN_CHUNK) world.stop.stop()
            }
        }
    }

    private fun completed(outcome: RunOutcome): RunOutcome.Completed {
        assertTrue("$outcome", outcome is RunOutcome.Completed)
        return outcome as RunOutcome.Completed
    }

    private fun state(jobId: String, source: String, path: String) =
        runBlocking { world.store.transaction { indexEntry(jobId, source, path)?.state } }
}
