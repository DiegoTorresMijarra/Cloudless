package app.devicecloud.engine.contract

import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.fakes.InMemorySourceReader
import app.devicecloud.engine.platform.fakes.RecordingBackgroundScheduler
import app.devicecloud.engine.protocol.HttpBackupProtocolClient
import app.devicecloud.engine.protocol.JobsResult
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.CancelRunRequest
import app.devicecloud.engine.protocol.v1.CompleteRunRequest
import app.devicecloud.engine.protocol.v1.OpenRunRequest
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.protocol.v1.RunState
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.run.PlanCoordinator
import app.devicecloud.engine.run.PlanOutcome
import app.devicecloud.engine.scan.DeletionDetector
import app.devicecloud.engine.scan.ScanWorld
import app.devicecloud.engine.scan.SourceScanner
import app.devicecloud.engine.schedule.Scheduler
import app.devicecloud.engine.session.SessionState
import app.devicecloud.engine.tus.TusUploader
import app.devicecloud.engine.tus.UploadOutcome
import app.devicecloud.engine.tus.UploadRequest
import app.devicecloud.engine.tus.UploadSource
import java.io.ByteArrayInputStream
import java.util.UUID
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** The plan of a Run, from opening it to closing it, against the real server. */
class PlanContractTest {
    private val channel = HttpChannel(
        ServerAddresses(RealServer.url, allowLoopbackHttp = true),
        AgentIdentity("0.1.0", "x86_64"),
        RealServer.session,
    )
    private val protocol = HttpBackupProtocolClient(channel)
    private val world = ScanWorld()
    private val opened = mutableSetOf<String>()

    @After
    fun cancelOpenRuns() {
        opened.forEach { runCatching { protocol.cancel(it, CancelRunRequest(failed = false, reason = null)) } }
    }

    @Test
    fun `A plan is closed by batches, resumed, and then finds what is unchanged and what was deleted`() {
        val sourceName = "docs-${UUID.randomUUID()}"
        val jobId = RealServer.createJob("plan-$sourceName", sourceName)
        val served = (protocol.getJobs(null) as JobsResult.Modified).value.jobs.single { it.id == jobId }
        val folder = InMemorySourceReader.folder("primary", world.folder)
        val job = served.copy(sources = listOf(AgentJobSource(sourceName, folder.clientPath, null)))
        val limits = protocol.getProtocol().limits
        // New bytes every time: known content would be linked instead of uploaded.
        val contents = listOf("a", "b", "c").associateWith { "$it-${UUID.randomUUID()}" }
        contents.forEach { (path, text) -> world.write(path, text) }

        val first = ready(plan(job, limits.copy(batchMaxEntries = 2)))

        val runId = first.serverRunId!!
        // Only the answer to an open of a run that already exists counts what the server received.
        val remote = protocol.openRun(OpenRunRequest(jobId, RunTrigger.MANUAL))
        assertEquals(runId, remote.id)
        assertEquals(RunState.UPLOADING, remote.state)
        assertEquals(2, remote.acceptedBatches)
        assertEquals(3, remote.acceptedEntries)
        assertEquals(first.id, ready(plan(job, limits)).id)

        val uploader = TusUploader(channel)
        val pending = protocol.listPendingUploads(runId).toList()
        assertEquals(3, pending.size)
        pending.forEach { upload ->
            val bytes = contents.getValue(upload.path).toByteArray()
            val request = UploadRequest(
                uploadId = upload.uploadId,
                runId = runId,
                nodePath = "${upload.source}/${upload.path}",
                sha256 = upload.sha256,
                size = upload.size,
                mtime = world.t0,
                maxPatchBytes = limits.maxPatchBytes,
            )
            val source = UploadSource { offset ->
                ByteArrayInputStream(bytes, offset.toInt(), bytes.size - offset.toInt())
            }
            val outcome = uploader.upload(request, source)
            assertTrue("$outcome", outcome is UploadOutcome.Confirmed)
        }
        complete(first)

        val second = ready(plan(job, limits))

        contents.keys.forEach { assertEquals(it, IndexState.Confirmed, state(jobId, sourceName, it)) }
        assertEquals(0, protocol.listPendingUploads(second.serverRunId!!).count())
        complete(second)

        world.files.delete("primary", "${world.folder}/b")
        val third = ready(plan(job, limits))

        assertEquals(IndexState.DeletionReported, state(jobId, sourceName, "b"))
        complete(third)
    }

    private fun plan(job: app.devicecloud.engine.protocol.v1.AgentJob, limits: ProtocolLimits): PlanOutcome {
        val coordinator = PlanCoordinator(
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
            world.settings,
        )
        return runBlocking { world.withPermit { coordinator.run(job, RunTrigger.MANUAL, limits, it) } }
    }

    private fun ready(outcome: PlanOutcome): LocalRun {
        assertTrue("$outcome", outcome is PlanOutcome.ReadyToUpload)
        return (outcome as PlanOutcome.ReadyToUpload).run.also { opened += it.serverRunId!! }
    }

    private fun complete(run: LocalRun) {
        assertEquals(RunState.COMPLETED, protocol.complete(run.serverRunId!!, CompleteRunRequest(emptyList())).state)
        runBlocking { world.store.transaction { putRun(run.copy(phase = RunPhase.Done)) } }
    }

    private fun state(jobId: String, source: String, path: String) =
        runBlocking { world.store.transaction { indexEntry(jobId, source, path)?.state } }
}
