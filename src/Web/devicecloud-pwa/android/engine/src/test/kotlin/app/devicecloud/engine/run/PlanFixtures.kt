package app.devicecloud.engine.run

import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.PendingPlanItem
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.SourceReader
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
import app.devicecloud.engine.protocol.v1.ReplanResponse
import app.devicecloud.engine.protocol.v1.RunIssue
import app.devicecloud.engine.protocol.v1.RunReport
import app.devicecloud.engine.protocol.v1.RunStats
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
    var deletionResult: (String) -> String = { DeletionEntryResults.ACCEPTED }
    /** The paths answered `link` that the close turns into uploads. */
    var converted: (String) -> Boolean = { false }
    /** The server does accept it; only the answer is lost. */
    var lostBatchAnswer: (Int) -> IOException? = { null }
    var lostCloseAnswer: (Int) -> IOException? = { null }
    var closeError: (Int) -> IOException? = { null }
    var answer: (ManifestBatchResponse) -> ManifestBatchResponse = { it }
    var jobRevision = 1
    private val accepted = LinkedHashMap<String, ManifestBatchResponse>()
    private var sent = 0
    var pendingUploads = mutableListOf<PendingUpload>()
    val replans = mutableListOf<ReplanRequest>()
    var replanAnswer: (ReplanRequest) -> ReplanResponse = { ReplanResponse("upload", "again-${it.entryId}", null) }
    val completes = mutableListOf<CompleteRunRequest>()
    var completeError: (Int) -> IOException? = { null }
    var report: (String) -> RunReport = { aReport(it) }
    var getRunAnswer: ((String) -> RunDto)? = null
    /** Upload ids whose content the server holds: they are not pending any more. */
    val committed = java.util.concurrent.ConcurrentHashMap.newKeySet<String>()
    /** Uploads the server refused for good. */
    val refused = java.util.concurrent.ConcurrentHashMap.newKeySet<String>()
    /** Entry ids in `hash_mismatch`: the only ones that may be replanned. */
    val mismatched = java.util.concurrent.ConcurrentHashMap.newKeySet<String>()
    private val reissued = LinkedHashMap<String, ReplanRequest>()
    private val reissuedIds = LinkedHashMap<String, String>()

    /** Not a proxy: it would wrap the `IOException`s, which Kotlin does not declare. */
    val client: BackupProtocolClient = object : BackupProtocolClient {
        override fun openRun(request: OpenRunRequest) = open(request)
        override fun getRun(runId: String) = getRunAnswer?.invoke(runId)
            ?: run?.takeIf { it.id == runId }
            ?: throw ProtocolException(404, "run_not_found")
        override fun submitBatch(runId: String, batch: ManifestBatchRequest) = submit(batch)
        override fun closePlan(runId: String, request: ClosePlanRequest) = close(request)
        override fun listPendingUploads(runId: String) = (uploads() + pendingUploads)
            .map { p ->
                val again = reissued[p.entryId] ?: return@map p
                PendingUpload(p.entryId, p.source, p.path, again.size, again.sha256, reissuedIds.getValue(p.entryId))
            }
            .filter { it.uploadId !in committed && it.uploadId !in refused }
            .asSequence()
        override fun cancel(runId: String, request: CancelRunRequest) {
            cancels += request
            run = null
            forget()
        }

        override fun getProtocol() = unexpected()
        override fun getJobs(etag: String?) = unexpected()
        override fun replan(runId: String, request: ReplanRequest): ReplanResponse {
            replans += request
            if (!mismatched.remove(request.entryId)) throw ProtocolException(409, "entry_not_replannable")
            return replanAnswer(request).also { answer ->
                answer.uploadId?.let {
                    reissued[request.entryId] = request
                    reissuedIds[request.entryId] = it
                }
            }
        }

        override fun complete(runId: String, request: CompleteRunRequest) = completed(runId, request)
        override fun getUpload(uploadId: String) = unexpected()
        override fun finalizeUpload(uploadId: String) = unexpected()
    }

    private fun completed(runId: String, request: CompleteRunRequest): RunReport {
        calls += "complete"
        completes += request
        if (run?.state == RunState.PLANNING) throw ProtocolException(409, "plan_not_finished")
        completeError(completes.size)?.let {
            // The server did complete it: only the answer was lost.
            run = null
            throw it
        }
        run = null
        return report(runId)
    }

    private fun unexpected(): Nothing = error("Not expected")

    private fun open(request: OpenRunRequest): RunDto {
        calls += "open"
        openError?.let { throw it }
        run?.let { return it.copy(resumed = true, acceptedBatches = batches.size) }
        opened++
        forget()
        return RunDto("run-$opened", request.jobId, RunState.PLANNING, null, jobRevision, world.clock.wallNow(), 0, 0, resumed = false)
            .also { run = it }
    }

    private fun forget() {
        batches.clear()
        accepted.clear()
    }

    private fun uploads() = accepted.flatMap { (id, response) ->
        val entries = batches.getValue(id).entries
        response.entries.mapNotNull {
            val e = entries[it.index]
            val upload = it.result == FileEntryResults.UPLOAD || (it.result == FileEntryResults.LINK && converted(e.path))
            if (upload) PendingUpload("e-${e.path}", e.source, e.path, e.size, e.sha256, "u-${e.path}") else null
        }
    }

    private fun submit(request: ManifestBatchRequest): ManifestBatchResponse {
        calls += "batch"
        beforeBatch()
        batchError(++sent)?.let { throw it }
        if (run == null) throw ProtocolException(409, "run_not_active")
        batches[request.batchId]?.let {
            if (it.toJson().toString() != request.toJson().toString()) throw ProtocolException(409, "batch_id_reused")
        }
        if (run?.state != RunState.PLANNING && request.batchId !in batches) throw ProtocolException(409, "plan_closed")
        received += request
        batches[request.batchId] = request
        val entries = request.entries.mapIndexed { i, e ->
            val code = result(e.path)
            FileEntryResult(i, "e-${e.path}", code, if (code == FileEntryResults.UPLOAD) "u-${e.path}" else null, null, null)
        }
        val deletions = request.deletions.mapIndexed { i, d -> DeletionEntryResult(i, "e-${d.path}", deletionResult(d.path), null) }
        val response = ManifestBatchResponse(request.batchId, entries, deletions)
        accepted[request.batchId] = response
        lostBatchAnswer(sent)?.let { throw it }
        return answer(response)
    }

    private fun close(request: ClosePlanRequest): ClosePlanOutcome {
        calls += "close"
        closes += request
        closeError(closes.size)?.let { throw it }
        val scripted = closeAnswers.removeFirstOrNull()
        val totals = ClosePlanRequest(
            batches.size,
            batches.values.sumOf { it.entries.size },
            batches.values.sumOf { it.deletions.size },
        )
        val result = scripted
            ?: if (totals == request) ClosePlanOutcome.Uploading(0, 0, null) else ClosePlanOutcome.Incomplete(request, totals)
        if (result is ClosePlanOutcome.Uploading) run = run?.copy(state = RunState.UPLOADING)
        if (result is ClosePlanOutcome.QuotaExceeded) run = null
        lostCloseAnswer(closes.size)?.let { throw it }
        return result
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
    var reader: SourceReader = scan.reader
    var job: AgentJob = aJob(source).copy(deleteMode = DeleteMode.PROPAGATE)
    val pauses = java.util.Collections.synchronizedList(mutableListOf<Duration>())
    var jobsAnswer: (String?) -> JobsResult = { JobsResult.NotModified(it ?: "") }
    private var ids = 0

    val scheduler = Scheduler(
        scan.store,
        scan.clock,
        { jobsAnswer(it) },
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
        { reader },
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

internal fun aReport(runId: String, state: RunState = RunState.COMPLETED, issues: List<RunIssue> = emptyList()) =
    RunReport(runId, state, RunStats(0, 0, 0, 0, 0L, 0L, 0, 0, 0, emptyMap(), emptyMap(), 0, 0, 0), issues)
