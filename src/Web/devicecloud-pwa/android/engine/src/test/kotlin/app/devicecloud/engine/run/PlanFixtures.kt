package app.devicecloud.engine.run

import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.PendingPlanItem
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.platform.fakes.InMemorySourceReader
import app.devicecloud.engine.platform.fakes.RecordingBackgroundScheduler
import app.devicecloud.engine.protocol.BackupProtocolClient
import app.devicecloud.engine.protocol.ClosePlanOutcome
import app.devicecloud.engine.protocol.JobsResult
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.CancelRunRequest
import app.devicecloud.engine.protocol.v1.ClosePlanRequest
import app.devicecloud.engine.protocol.v1.DeletionEntryResult
import app.devicecloud.engine.protocol.v1.DeletionEntryResults
import app.devicecloud.engine.protocol.v1.DeleteMode
import app.devicecloud.engine.protocol.v1.FileEntryResult
import app.devicecloud.engine.protocol.v1.FileEntryResults
import app.devicecloud.engine.protocol.v1.ManifestBatchRequest
import app.devicecloud.engine.protocol.v1.ManifestBatchResponse
import app.devicecloud.engine.protocol.v1.OpenRunRequest
import app.devicecloud.engine.protocol.v1.PendingUpload
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.RunDto
import app.devicecloud.engine.protocol.v1.RunState
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.scan.DeletionDetector
import app.devicecloud.engine.scan.ScanWorld
import app.devicecloud.engine.scan.SourceScanner
import app.devicecloud.engine.scan.aJob
import app.devicecloud.engine.schedule.Scheduler
import app.devicecloud.engine.session.SessionState
import java.io.IOException
import app.devicecloud.engine.protocol.v1.CompleteRunRequest
import app.devicecloud.engine.protocol.v1.ReplanRequest
import kotlin.time.Duration
import kotlinx.coroutines.runBlocking

/**
 * The server side of a plan: it remembers each batch by its id, answers what [result] says and keeps what was
 * asked of it, in [calls].
 */
internal class FakeBackup(private val world: ScanWorld) {
    var run: RunDto? = null
    var opened = 0
    val calls = mutableListOf<String>()
    val batches = LinkedHashMap<String, ManifestBatchRequest>()
    val received = mutableListOf<ManifestBatchRequest>()
    val closes = mutableListOf<ClosePlanRequest>()
    val cancels = mutableListOf<CancelRunRequest>()
    var openError: ProtocolException? = null
    var batchError: (Int) -> IOException? = { null }
    var result: (String) -> String = { FileEntryResults.UPLOAD }
    var closeAnswers = ArrayDeque<ClosePlanOutcome>()
    var beforeBatch: () -> Unit = {}
    private var sent = 0

    /** Not a proxy: it would wrap the `IOException`s, which Kotlin does not declare. */
    val client: BackupProtocolClient = object : BackupProtocolClient {
        override fun openRun(request: OpenRunRequest) = open(request)
        override fun getRun(runId: String) = run!!
        override fun submitBatch(runId: String, batch: ManifestBatchRequest) = submit(batch)
        override fun closePlan(runId: String, request: ClosePlanRequest) = close(request)
        override fun listPendingUploads(runId: String) = emptySequence<PendingUpload>()
        override fun cancel(runId: String, request: CancelRunRequest) {
            cancels += request
            run = null
        }

        override fun getProtocol() = unexpected()
        override fun getJobs(etag: String?) = unexpected()
        override fun replan(runId: String, request: ReplanRequest) = unexpected()
        override fun complete(runId: String, request: CompleteRunRequest) = unexpected()
        override fun getUpload(uploadId: String) = unexpected()
        override fun finalizeUpload(uploadId: String) = unexpected()
    }

    private fun unexpected(): Nothing = error("Not expected")

    private fun open(request: OpenRunRequest): RunDto {
        calls += "open"
        openError?.let { throw it }
        run?.let { return it.copy(resumed = true, acceptedBatches = batches.size) }
        opened++
        batches.clear()
        return RunDto("run-$opened", request.jobId, RunState.PLANNING, null, 1, world.clock.wallNow(), 0, 0, resumed = false)
            .also { run = it }
    }

    private fun submit(request: ManifestBatchRequest): ManifestBatchResponse {
        calls += "batch"
        beforeBatch()
        batchError(++sent)?.let { throw it }
        received += request
        batches[request.batchId] = request
        val entries = request.entries.mapIndexed { i, e ->
            val code = result(e.path)
            FileEntryResult(i, "e-${e.path}", code, if (code == FileEntryResults.UPLOAD) "u-${e.path}" else null, null, null)
        }
        val deletions = request.deletions.mapIndexed { i, d -> DeletionEntryResult(i, "e-${d.path}", DeletionEntryResults.ACCEPTED, null) }
        return ManifestBatchResponse(request.batchId, entries, deletions)
    }

    private fun close(request: ClosePlanRequest): ClosePlanOutcome {
        calls += "close"
        closes += request
        val answer = closeAnswers.removeFirstOrNull() ?: ClosePlanOutcome.Uploading(0, 0, null)
        if (answer is ClosePlanOutcome.Uploading) run = run?.copy(state = RunState.UPLOADING)
        if (answer is ClosePlanOutcome.QuotaExceeded) run = null
        return answer
    }

    /** What `complete` (0240) leaves behind: the server run is over. */
    fun finish() {
        run = null
    }
}

internal class PlanWorld {
    val scan = ScanWorld()
    val server = FakeBackup(scan)
    val source = AgentJobSource("docs", InMemorySourceReader.folder("primary", scan.folder).clientPath, null)
    var job: AgentJob = aJob(source).copy(deleteMode = DeleteMode.PROPAGATE)
    val pauses = mutableListOf<Duration>()
    private var ids = 0

    val scheduler = Scheduler(
        scan.store,
        scan.clock,
        { JobsResult.NotModified(it ?: "") },
        { SessionState.Active },
        RecordingBackgroundScheduler(),
        "1.0.0",
    )

    fun write(vararg paths: String) = paths.forEach { scan.write(it) }

    /** A coordinator of a new process: it has nothing but the store. */
    fun coordinator() = PlanCoordinator(
        server.client,
        scan.gate,
        SourceScanner(scan.gate, scan.clock, scan.engine(), scan.settings),
        DeletionDetector(scan.gate, scan.settings),
        scheduler,
        scan.clock,
        scan.stop,
        { scan.reader },
        scan.settings,
        { "id-${++ids}" },
        { pauses += it },
    )

    fun plan(trigger: RunTrigger = RunTrigger.SCHEDULED): PlanOutcome = runBlocking {
        scan.withPermit { coordinator().run(job, trigger, scan.limits, it) }
    }

    fun <T> read(block: app.devicecloud.engine.platform.StateTransaction.() -> T): T =
        runBlocking { scan.store.transaction(block) }

    fun runs(): List<LocalRun> = read { runs(job.id) }
    fun lastRun(): LocalRun = runs().first()
    fun pending(): List<PendingPlanItem> = read { pendingPlan(job.id, null, 10_000) }
    fun note(key: String): StatusNote? = read { statusNotes().firstOrNull { it.key == key } }

    /** What 0240 does once the uploads are done. */
    fun complete() {
        read {
            unfinishedRuns().forEach { putRun(it.copy(phase = RunPhase.Done, finishedAt = scan.clock.wallNow())) }
        }
        server.finish()
    }
}
