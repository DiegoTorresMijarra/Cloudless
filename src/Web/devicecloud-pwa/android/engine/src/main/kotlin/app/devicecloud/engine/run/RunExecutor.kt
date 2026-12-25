package app.devicecloud.engine.run

import app.devicecloud.engine.gate.LeaseLost
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.ConditionState
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.IndexState
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.platform.isStopped
import app.devicecloud.engine.protocol.BackupProtocolClient
import app.devicecloud.engine.protocol.ProtocolFailure
import app.devicecloud.engine.protocol.failure
import app.devicecloud.engine.protocol.interruptibleBy
import app.devicecloud.engine.protocol.interrupting
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.CancelRunRequest
import app.devicecloud.engine.protocol.v1.ClientIssue
import app.devicecloud.engine.protocol.v1.CompleteRunRequest
import app.devicecloud.engine.protocol.v1.FileEntryResults
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.protocol.v1.RunReport
import app.devicecloud.engine.protocol.v1.RunState
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.schedule.forgetStop
import app.devicecloud.engine.scan.DeletionDetector
import app.devicecloud.engine.scan.ScanSettings
import app.devicecloud.engine.scan.SourceScanner
import app.devicecloud.engine.schedule.Scheduler
import app.devicecloud.engine.tus.BandwidthLimiter
import app.devicecloud.engine.tus.UploadOutcome
import app.devicecloud.engine.tus.UploadRequest
import app.devicecloud.engine.tus.UploadSource
import java.io.IOException
import java.text.Normalizer
import java.util.Locale
import java.util.UUID
import kotlin.coroutines.cancellation.CancellationException
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject

/** One file through tus; `TusUploader::upload` is the real one. */
interface FileUploader {
    fun upload(request: UploadRequest, source: UploadSource, stop: StopSignal, onLocation: (String) -> Unit): UploadOutcome

    /**
     * Gives up the upload of an entry that will not be sent: the resource it may hold counts against the open uploads of
     * the Device until the server drops it. It may fail with an `IOException`.
     */
    fun abandon(request: UploadRequest, stop: StopSignal)
}

sealed interface RunOutcome {
    /** The server completed the run; [report] is what it answered. */
    data class Completed(val run: LocalRun, val report: RunReport) : RunOutcome

    /** The conditions of the Job stopped holding: the run stays open for another slice. */
    data object Paused : RunOutcome

    data object Stopped : RunOutcome

    data class Rejected(val code: String) : RunOutcome

    data class Deferred(val retryAfter: Duration?) : RunOutcome

    /** It could not go on; another slice continues from what was saved. */
    data class Interrupted(val cause: IOException) : RunOutcome

    /** The server ended the run. */
    data class Ended(val run: LocalRun) : RunOutcome

    /** The run was cancelled as failed because of a failure of our own. */
    data class Failed(val run: LocalRun, val cause: Exception) : RunOutcome

    data object JobOutdated : RunOutcome
}

/** A whole run of a Job: plan, uploads and `complete` (app-android.md §6). */
class RunExecutor(
    private val protocol: BackupProtocolClient,
    private val gate: RunGate,
    scanner: SourceScanner,
    detector: DeletionDetector,
    private val scheduler: Scheduler,
    private val clock: EngineClock,
    private val stop: StopSignal,
    private val readers: (AgentJobSource) -> SourceReader,
    private val conditions: DeviceConditions,
    private val files: FileUploader,
    private val limiter: BandwidthLimiter = BandwidthLimiter(),
    private val settings: ScanSettings = ScanSettings(),
    newId: () -> String = { UUID.randomUUID().toString() },
    private val pause: suspend (Duration) -> Unit = { delay(it) },
    private val recheck: suspend () -> Unit = { delay(CONDITION_RECHECK) },
) {
    private val planner =
        PlanCoordinator(protocol, gate, scanner, detector, scheduler, clock, stop, readers, settings, newId) { stop.interrupting { pause(it) } }

    /** One slice of the run of the Job: it starts it, or goes on from what was saved. */
    suspend fun run(job: AgentJob, trigger: RunTrigger, limits: ProtocolLimits, permit: RunPermit): RunOutcome =
        try {
            var restarted = false
            var outcome: RunOutcome? = null
            while (outcome == null) {
                outcome = step(job, trigger, limits, permit)
                // Cut by its maximum duration: it goes on in a new run, only once.
                val over = outcome as? RunOutcome.Ended
                if (over?.run?.endReason == MAX_DURATION && !restarted) {
                    restarted = true
                    outcome = null
                }
            }
            outcome
        } catch (_: LeaseLost) {
            RunOutcome.Stopped
        } catch (e: CancellationException) {
            throw e
        } catch (e: IOException) {
            // A call cancelled by the stop fails like one without network.
            if (stop.isStopped) RunOutcome.Stopped else RunOutcome.Interrupted(e)
        } catch (e: Exception) {
            failed(job, e, permit)
        }

    /** Null when another run of the Job has to follow. */
    private suspend fun step(job: AgentJob, trigger: RunTrigger, limits: ProtocolLimits, permit: RunPermit): RunOutcome? {
        if (stop.isStopped) return RunOutcome.Stopped
        // A `complete` whose answer was lost is repeated before anything else: opening would start another run.
        var run = gate.transaction(permit) {
            unfinishedRuns().firstOrNull { it.jobId == job.id && it.phase == RunPhase.Completing && it.serverRunId != null }
        } ?: when (val planned = planner.run(job, trigger, limits, permit)) {
            is PlanOutcome.ReadyToUpload -> planned.run
            is PlanOutcome.Rejected -> return RunOutcome.Rejected(planned.code)
            is PlanOutcome.Deferred -> return RunOutcome.Deferred(planned.retryAfter)
            is PlanOutcome.Interrupted -> throw planned.cause
            is PlanOutcome.Ended -> return RunOutcome.Ended(planned.run)
            PlanOutcome.Stopped -> return RunOutcome.Stopped
            PlanOutcome.JobOutdated -> return RunOutcome.JobOutdated
        }
        return try {
            if (run.phase != RunPhase.Completing) {
                uploads(run, job, trigger, limits, permit)?.let { return it }
                run = run.copy(phase = RunPhase.Completing)
                gate.transaction(permit) { putRun(run) }
            }
            complete(run, job, permit)
        } catch (e: ProtocolException) {
            refused(run, e, permit)
        }
    }

    /** Null when the run is ready to be completed. */
    private suspend fun uploads(
        run: LocalRun,
        job: AgentJob,
        trigger: RunTrigger,
        limits: ProtocolLimits,
        permit: RunPermit,
    ): RunOutcome? {
        val rate = scheduler.uploadBandwidthLimit()
        // Setting it again would forget what was just sent.
        if (limiter.bytesPerSecond != rate) limiter.setRate(rate)
        val manual = trigger == RunTrigger.MANUAL || run.trigger == RunTrigger.MANUAL.wire
        fun pass(halt: StopSignal) =
            UploadPass(protocol, gate, clock, readers, files, settings, pause, run, job, limits, permit, halt)
        if (!manual && !conditionsHold(job)) {
            // The server may hold uploads that were never saved here: they are pending too.
            pass(stop).adopt()
            if (pending(run, permit)) return RunOutcome.Paused
        }

        var paused = false
        val halt = MutableStateFlow<StopReason?>(null)
        val left = coroutineScope {
            val watchers = listOfNotNull(
                launch { halt.value = stop.requested().filterNotNull().first() },
                if (manual) {
                    null
                } else {
                    launch {
                        do {
                            recheck()
                        } while (conditionsHold(job))
                        paused = true
                        halt.value = StopReason.SystemStopped
                    }
                },
            )
            // The stop of the caller is seen at once, not when the watcher gets to run.
            val pass = pass(StopSignal { stop.requested().takeIf { it.value != null } ?: halt })
            try {
                pass.upload()
            } catch (e: IOException) {
                // The conditions stopped holding during a call, which was cancelled.
                if (!paused && !stop.isStopped) throw e
                UploadPass.Left(e, null)
            } finally {
                watchers.forEach { it.cancel() }
            }
        }
        return when {
            stop.isStopped -> RunOutcome.Stopped
            left == null -> null
            paused -> RunOutcome.Paused
            left.retryAfter != null -> {
                scheduler.defer(left.retryAfter)
                RunOutcome.Deferred(left.retryAfter)
            }
            else -> RunOutcome.Interrupted(left.error ?: RunStuck("Some uploads are left."))
        }
    }

    private suspend fun pending(run: LocalRun, permit: RunPermit): Boolean = gate.transaction(permit) {
        var after: Long? = null
        var found = false
        do {
            val page = runEntries(run.id, after, settings.batchSize)
            found = page.any { it.result == FileEntryResults.UPLOAD }
            after = page.lastOrNull()?.seq
        } while (!found && page.size >= settings.batchSize)
        found
    }

    /** `Unknown` counts as met (app-android.md §5). */
    private fun conditionsHold(job: AgentJob): Boolean =
        !(job.schedule.wifiOnly && conditions.unmeteredNetwork() == ConditionState.NotMet) &&
            !(job.schedule.chargingOnly && conditions.externalPower() == ConditionState.NotMet)

    /** Null when the plan of the run goes on in another one. */
    private suspend fun complete(run: LocalRun, job: AgentJob, permit: RunPermit): RunOutcome? {
        val issues = gate.transaction(permit) {
            runIssues(run.id).filter { it.code.startsWith("client_") }.sortedBy { it.seq }.take(MAX_CLIENT_ISSUES)
                .map { ClientIssue(it.sourceName, it.relativePath.orEmpty(), it.code) }
        }
        val report = call { complete(run.serverRunId!!, CompleteRunRequest(issues)) }
        val done = run.copy(
            phase = RunPhase.Done,
            finishedAt = clock.wallNow(),
            statsJson = run.statsJson.withReport(report),
        )
        gate.transaction(permit) {
            if (report.issues.size < MAX_REPORT_ISSUES) confirmLinks(run, report)
            forgetDeletions(job)
            // With a file left out for the quota, the Device is still short of it: the accepted plan
            // had removed the note, and one refused upload of a live Run writes none.
            if (report.issues.any { it.code == QUOTA_EXCEEDED }) {
                putStatusNote(quotaNote(run.jobId, null, clock.wallNow()))
            } else {
                deleteStatusNote("$QUOTA_EXCEEDED:${run.jobId}")
            }
            forgetStop(run.jobId)
            putRun(done)
        }
        val more = gate.transaction(permit) { pendingPlan(run.jobId, null, 1).isNotEmpty() }
        return if (more) null else RunOutcome.Completed(done, report)
    }

    /** A link has its version when the report does not say otherwise. */
    private fun StateTransaction.confirmLinks(run: LocalRun, report: RunReport) {
        // A name in conflict is a version under another name: the content is there.
        val failed = report.issues.filter { it.code != NAME_CONFLICT }.map { it.path.key() }.toSet()
        var after: Long? = null
        do {
            val page = runEntries(run.id, after, settings.batchSize)
            page.filter { it.result == FileEntryResults.LINK }.forEach { entry ->
                if ("${entry.sourceName}/${entry.relativePath}".key() in failed) return@forEach
                val known = indexEntry(run.jobId, entry.sourceName, entry.relativePath) ?: return@forEach
                if (known.state == IndexState.Pending && known.sha256 == entry.sha256) {
                    putIndexEntry(known.copy(state = IndexState.Confirmed, confirmedAt = clock.wallNow()))
                }
            }
            after = page.lastOrNull()?.seq
        } while (page.size >= settings.batchSize)
    }

    private fun String.key() = Normalizer.normalize(this, Normalizer.Form.NFC).lowercase(Locale.ROOT)

    /** The server has applied the deletions it accepted. */
    private fun StateTransaction.forgetDeletions(job: AgentJob) {
        job.sources.forEach { source ->
            var after: String? = null
            do {
                val page = indexEntries(job.id, source.name, after, settings.batchSize)
                page.filter { it.state == IndexState.DeletionReported }
                    .forEach { deleteIndexEntry(job.id, source.name, it.relativePath) }
                after = page.lastOrNull()?.relativePath
            } while (page.size >= settings.batchSize)
        }
    }

    private fun String?.withReport(report: RunReport): String {
        val json = this?.let { JSONObject(it) } ?: JSONObject()
        val issues = JSONArray()
        report.issues.forEach {
            issues.put(JSONObject().put("path", it.path).put("code", it.code).put("severity", it.severity.wire))
        }
        return json.put("report", JSONObject().put("state", report.state.wire).put("issues", issues)).toString()
    }

    /** The server did not accept something that concerns the whole run. */
    private suspend fun refused(run: LocalRun, error: ProtocolException, permit: RunPermit): RunOutcome? {
        if (error.failure in LIMITS) {
            scheduler.defer(error.retryAfter)
            return RunOutcome.Deferred(error.retryAfter)
        }
        if (error.status == 401) return error.code?.let { RunOutcome.Rejected(it) } ?: RunOutcome.Interrupted(error)
        if (error.failure !in OVER && error.failure != ProtocolFailure.QUOTA_EXCEEDED) {
            return RunOutcome.Interrupted(error)
        }
        val remote = try {
            call { getRun(run.serverRunId!!) }
        } catch (e: ProtocolException) {
            if (e.failure !in OVER) throw e
            null
        }
        val phase = when (remote?.state) {
            RunState.PLANNING, RunState.UPLOADING -> return RunOutcome.Interrupted(error)
            // The report is still to be asked for.
            RunState.COMPLETED, RunState.COMPLETED_WITH_ERRORS -> {
                if (run.phase == RunPhase.Completing) return RunOutcome.Interrupted(error)
                gate.transaction(permit) { putRun(run.copy(phase = RunPhase.Completing)) }
                return null
            }
            RunState.CANCELLED -> RunPhase.Cancelled
            RunState.ABANDONED -> if (remote.endReason == MAX_DURATION) RunPhase.Done else RunPhase.Failed
            else -> RunPhase.Failed
        }
        val reason = remote?.endReason ?: error.code
        val over = run.copy(phase = phase, finishedAt = clock.wallNow(), endReason = reason)
        gate.transaction(permit) {
            if (reason == QUOTA_EXCEEDED) putStatusNote(quotaNote(run.jobId, null, clock.wallNow()))
            putRun(over)
        }
        return RunOutcome.Ended(over)
    }

    /** A failure of our own: the run cannot go on as it is, and it is not left open. */
    private suspend fun failed(job: AgentJob, cause: Exception, permit: RunPermit): RunOutcome {
        val run = gate.transaction(permit) { unfinishedRuns().firstOrNull { it.jobId == job.id } } ?: throw cause
        val reason = cause.javaClass.simpleName
        run.serverRunId?.let { id ->
            try {
                withContext(Dispatchers.IO) { protocol.cancel(id, CancelRunRequest(true, reason)) }
            } catch (_: IOException) {
                // The server abandons it by inactivity.
            }
        }
        val over = run.copy(phase = RunPhase.Failed, finishedAt = clock.wallNow(), endReason = reason)
        gate.transaction(permit) {
            deletePendingPlan(run.jobId)
            forgetStop(run.jobId)
            putRun(over)
        }
        return RunOutcome.Failed(over, cause)
    }

    private suspend fun <T> call(block: BackupProtocolClient.() -> T): T =
        withContext(Dispatchers.IO) { interruptibleBy(stop) { protocol.block() } }

    companion object {
        val CONDITION_RECHECK = 60.seconds
        const val MAX_PARALLEL_UPLOADS = 2

        private const val MAX_DURATION = "max_duration"
        private const val MAX_CLIENT_ISSUES = 1000
        private const val MAX_REPORT_ISSUES = 1000
        private const val NAME_CONFLICT = "name_conflict"
        private val LIMITS = setOf(ProtocolFailure.RATE_LIMITED, ProtocolFailure.RUN_LIMIT_EXCEEDED, ProtocolFailure.THROTTLED)

        /** The run may not be running any more. */
        internal val OVER = setOf(
            ProtocolFailure.RUN_NOT_ACTIVE,
            ProtocolFailure.RUN_NOT_FOUND,
            ProtocolFailure.JOB_NOT_FOUND,
            ProtocolFailure.GONE,
            ProtocolFailure.SPACE_DELETING,
        )
    }
}
