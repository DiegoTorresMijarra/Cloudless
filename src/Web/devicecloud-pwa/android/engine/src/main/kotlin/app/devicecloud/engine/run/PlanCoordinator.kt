package app.devicecloud.engine.run

import app.devicecloud.engine.gate.LeaseLost
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.protocol.BackupProtocolClient
import app.devicecloud.engine.protocol.ProtocolFailure
import app.devicecloud.engine.protocol.failure
import app.devicecloud.engine.protocol.interruptibleBy
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.CancelRunRequest
import app.devicecloud.engine.protocol.v1.OpenRunRequest
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.protocol.v1.RunDto
import app.devicecloud.engine.protocol.v1.RunState
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.scan.DeletionDetector
import app.devicecloud.engine.scan.ScanSettings
import app.devicecloud.engine.scan.SourceScanner
import app.devicecloud.engine.schedule.Scheduler
import app.devicecloud.engine.schedule.forgetStop
import java.io.IOException
import java.util.UUID
import kotlin.time.Duration
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext

sealed interface PlanOutcome {
    /** The plan is closed: what is left are the uploads and `complete`. */
    data class ReadyToUpload(val run: LocalRun) : PlanOutcome

    /** The server did not open a run for the Job. */
    data class Rejected(val code: String) : PlanOutcome

    /** A limit was reached; the scheduler holds the runs. */
    data class Deferred(val retryAfter: Duration?) : PlanOutcome

    /** It could not go on; another slice continues from what was saved. */
    data class Interrupted(val cause: IOException) : PlanOutcome

    /** The run is over, locally and on the server. */
    data class Ended(val run: LocalRun) : PlanOutcome

    data object Stopped : PlanOutcome

    /** The copy of the Job is older than the one of the run: the Jobs have to be asked for first. */
    data object JobOutdated : PlanOutcome
}

/** `LocalRunEntry.result` of an entry that is left out of the plan: the uploads must skip it. */
const val WITHDRAWN = "withdrawn"

/**
 * The part of a run that goes from opening it to closing its plan (app-android.md §6). Each step is saved before
 * the server is told, so that another slice goes on from there.
 */
class PlanCoordinator(
    private val protocol: BackupProtocolClient,
    private val gate: RunGate,
    scanner: SourceScanner,
    detector: DeletionDetector,
    private val scheduler: Scheduler,
    private val clock: EngineClock,
    private val stop: StopSignal,
    readers: (AgentJobSource) -> SourceReader,
    settings: ScanSettings = ScanSettings(),
    private val newId: () -> String = { UUID.randomUUID().toString() },
    pause: suspend (Duration) -> Unit = { delay(it) },
) {
    private val builder = PlanBuilder(gate, scanner, detector, clock, readers, settings)
    private val sender = PlanSender(protocol, gate, detector, clock, stop, readers, settings, newId, pause)

    suspend fun run(job: AgentJob, trigger: RunTrigger, limits: ProtocolLimits, permit: RunPermit): PlanOutcome =
        try {
            var outcome: PlanOutcome? = cancelledMeanwhile(job, permit)
            var attempts = 0
            while (outcome == null && attempts++ < ATTEMPTS) outcome = attempt(job, trigger, limits, permit)
            outcome ?: PlanOutcome.Interrupted(RunStuck("The plan was outdated $ATTEMPTS times in a row."))
        } catch (_: LeaseLost) {
            PlanOutcome.Stopped
        } catch (e: ProtocolException) {
            if (e.failure in LIMITS) {
                scheduler.defer(e.retryAfter)
                PlanOutcome.Deferred(e.retryAfter)
            } else {
                PlanOutcome.Interrupted(e)
            }
        } catch (e: IOException) {
            PlanOutcome.Interrupted(e)
        }

    /**
     * The run that was left unfinished may have been cancelled from the web while the process was dead: it ends
     * here and the Job waits for its next pauta (0243). What the user asked for after it started copies anyway.
     */
    private suspend fun cancelledMeanwhile(job: AgentJob, permit: RunPermit): PlanOutcome? {
        val run = gate.transaction(permit) {
            val open = unfinishedRuns().firstOrNull { it.jobId == job.id && it.serverRunId != null }
            open?.takeIf { run -> pendingUserRuns().none { it.jobId == job.id && it.requestedAt > run.startedAt } }
        } ?: return null
        val remote = try {
            call { getRun(run.serverRunId!!) }
        } catch (e: ProtocolException) {
            if (e.failure !in OVER) throw e
            return null
        }
        if (remote.state != RunState.CANCELLED) return null
        return PlanOutcome.Ended(gate.transaction(permit) { end(run, RunPhase.Cancelled, remote.endReason) })
    }

    /** Null when the run had to be given up and another one opened. */
    private suspend fun attempt(
        job: AgentJob,
        trigger: RunTrigger,
        limits: ProtocolLimits,
        permit: RunPermit,
    ): PlanOutcome? {
        val server = try {
            call { openRun(OpenRunRequest(job.id, trigger)) }
        } catch (e: ProtocolException) {
            val code = e.failure.code
            if (e.failure !in REJECTIONS || code == null) throw e
            if (e.failure in FAILED_OPENS) gate.transaction(permit) { failToOpen(job, trigger, code) }
            return PlanOutcome.Rejected(code)
        }
        var run = when (val resumed = resume(job, server, trigger, permit)) {
            Resumed.Outdated -> return PlanOutcome.JobOutdated
            Resumed.Reopen -> return null
            is Resumed.Run -> resumed.run
        }
        // Only now is the run going on: a request to run is not spent on a Job that has to be asked for again.
        scheduler.runOpened(job.id)
        if (run.phase == RunPhase.Uploading || run.phase == RunPhase.Completing) return PlanOutcome.ReadyToUpload(run)
        return try {
            if (run.phase == RunPhase.Scanning) {
                run = builder.build(run, job, limits, permit) ?: return PlanOutcome.Stopped
            }
            sender.send(run, job, limits, permit) ?: run {
                cancel(server.id)
                gate.transaction(permit) { end(run, RunPhase.Failed, "plan_outdated") }
                null
            }
        } catch (e: ProtocolException) {
            if (e.failure !in OVER) throw e
            ended(run, e, permit)
        }
    }

    /** The server says the run is no longer running. */
    private suspend fun ended(run: LocalRun, error: ProtocolException, permit: RunPermit): PlanOutcome {
        val remote = if (error.failure == ProtocolFailure.RUN_NOT_ACTIVE) call { getRun(run.serverRunId!!) } else null
        val phase = if (remote?.state == RunState.CANCELLED) RunPhase.Cancelled else RunPhase.Failed
        val reason = remote?.endReason ?: error.code
        val over = gate.transaction(permit) {
            // The answer of the close that said it was lost.
            if (reason == QUOTA_EXCEEDED) putStatusNote(quotaNote(run.jobId, null, clock.wallNow()))
            end(run, phase, reason)
        }
        return PlanOutcome.Ended(over)
    }

    private sealed interface Resumed {
        data class Run(val run: LocalRun) : Resumed

        data object Outdated : Resumed

        data object Reopen : Resumed
    }

    /**
     * The local run that goes with the one of the server, by the phase of each. A run cut while scanning goes on
     * also under another server run: what it has read is not read again.
     */
    private suspend fun resume(job: AgentJob, server: RunDto, trigger: RunTrigger, permit: RunPermit): Resumed {
        val mine = gate.transaction(permit) {
            val unfinished = unfinishedRuns().filter { it.jobId == job.id }
            val same = unfinished.firstOrNull { it.serverRunId == server.id && it.phase != RunPhase.Scanning }
            val cut = unfinished.firstOrNull { it.phase == RunPhase.Scanning }?.takeIf {
                same == null && (it.serverRunId == server.id || server.state != RunState.UPLOADING)
            }
            val mine = same ?: cut
            unfinished.filter { it.id != mine?.id }.forEach { end(it, RunPhase.Failed, "superseded") }
            mine
        }
        if (mine != null && mine.phase != RunPhase.Scanning) return Resumed.Run(mine)
        if (mine == null && server.state == RunState.UPLOADING) {
            return Resumed.Run(create(job, server, trigger, RunPhase.Uploading, permit))
        }
        // The copy of the Job is older: its sources and destination may not be the ones of the run.
        if (server.jobRevision > job.revision) return Resumed.Outdated
        if (server.jobRevision < job.revision) {
            cancel(server.id)
            return Resumed.Reopen
        }
        // A plan the server holds in part cannot be rebuilt: the totals of the close would not match.
        if (server.acceptedBatches > 0) {
            gate.transaction(permit) { deletePendingPlan(job.id) }
            cancel(server.id)
            return Resumed.Reopen
        }
        if (mine != null) {
            val adopted = mine.copy(
                serverRunId = server.id,
                jobRevision = server.jobRevision.toLong(),
                trigger = trigger.wire,
                scanId = newId(),
            )
            gate.transaction(permit) {
                if (mine.jobRevision != adopted.jobRevision) deletePendingPlan(job.id)
                putRun(adopted)
            }
            return Resumed.Run(adopted)
        }
        gate.transaction(permit) {
            // What was left of a plan made for another revision of the Job no longer holds.
            val latest = runs(job.id, 0, 1).firstOrNull()
            if (latest != null && latest.jobRevision != server.jobRevision.toLong()) deletePendingPlan(job.id)
        }
        return Resumed.Run(create(job, server, trigger, RunPhase.Scanning, permit))
    }

    private suspend fun create(
        job: AgentJob,
        server: RunDto,
        trigger: RunTrigger,
        phase: RunPhase,
        permit: RunPermit,
    ): LocalRun {
        val run = LocalRun(
            id = newId(),
            jobId = job.id,
            jobRevision = server.jobRevision.toLong(),
            serverRunId = server.id,
            trigger = trigger.wire,
            kind = RunKind.Normal,
            phase = phase,
            scanId = newId(),
            startedAt = clock.wallNow(),
            finishedAt = null,
            endReason = null,
            // A run that starts here already uploading: what the server holds for it is not known yet.
            statsJson = if (phase == RunPhase.Uploading) PendingAdoption.MARK else null,
        )
        gate.transaction(permit) { putRun(run) }
        return run
    }

    /**
     * A Job the server does not let run would be refused again and again without a word: it counts as a failed
     * run, which alerts and leaves the Job waiting for its next pauta (§10).
     */
    private fun StateTransaction.failToOpen(job: AgentJob, trigger: RunTrigger, code: String) {
        val open = unfinishedRuns().filter { it.jobId == job.id }
        open.forEach { end(it, RunPhase.Failed, code) }
        if (open.isNotEmpty()) return
        val now = clock.wallNow()
        // A request to run stays until a run opens, so every tick asks again: the same refusal keeps its row, which
        // is not to push the history and the pending alerts out (§13).
        val last = runs(job.id, 0, 1).firstOrNull()
        if (job.runRequested && last != null && last.phase == RunPhase.Failed && last.serverRunId == null &&
            last.endReason == code && last.jobRevision == job.revision.toLong()
        ) {
            putRun(last.copy(trigger = trigger.wire, startedAt = now, finishedAt = now))
            return
        }
        putRun(
            LocalRun(
                newId(), job.id, job.revision.toLong(), null, trigger.wire, RunKind.Normal,
                RunPhase.Failed, newId(), now, now, code, null,
            ),
        )
    }

    private fun StateTransaction.end(run: LocalRun, phase: RunPhase, reason: String?): LocalRun {
        // A plan that never closed did not reach the server whole: its rest is not something to continue with.
        if (run.phase != RunPhase.Uploading && run.phase != RunPhase.Completing) deletePendingPlan(run.jobId)
        forgetStop(run.jobId)
        return run.copy(phase = phase, finishedAt = clock.wallNow(), endReason = reason).also { putRun(it) }
    }

    /** Not cut by the stop: it is what closes a run that will not go on. */
    private suspend fun cancel(serverRunId: String) =
        withContext(Dispatchers.IO) { protocol.cancel(serverRunId, CancelRunRequest(false, null)) }

    private suspend fun <T> call(block: BackupProtocolClient.() -> T): T =
        withContext(Dispatchers.IO) { interruptibleBy(stop) { protocol.block() } }

    private companion object {
        const val ATTEMPTS = 3
        val LIMITS = setOf(ProtocolFailure.RATE_LIMITED, ProtocolFailure.RUN_LIMIT_EXCEEDED, ProtocolFailure.THROTTLED)
        val REJECTIONS = setOf(
            ProtocolFailure.JOB_DISABLED,
            ProtocolFailure.JOB_TARGET_UNAVAILABLE,
            ProtocolFailure.JOB_NOT_AUTHORIZED,
            ProtocolFailure.JOB_NOT_FOUND,
        )
        /** The other two only say what the next query of the Jobs will say too. */
        val FAILED_OPENS = setOf(ProtocolFailure.JOB_TARGET_UNAVAILABLE, ProtocolFailure.JOB_NOT_AUTHORIZED)
        val OVER = setOf(
            ProtocolFailure.RUN_NOT_ACTIVE,
            ProtocolFailure.RUN_NOT_FOUND,
            ProtocolFailure.JOB_NOT_FOUND,
            ProtocolFailure.GONE,
            ProtocolFailure.SPACE_DELETING,
        )
    }
}
