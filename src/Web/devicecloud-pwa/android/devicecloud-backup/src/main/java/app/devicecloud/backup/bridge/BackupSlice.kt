package app.devicecloud.backup.bridge

import app.devicecloud.engine.tus.UploadOutcome
import app.devicecloud.engine.tus.UploadRequest
import app.devicecloud.engine.schedule.releaseStoppedRun
import app.devicecloud.engine.gate.LeaseLost
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.ExecutionContext
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.MissingCheck
import app.devicecloud.engine.platform.PlanItemKind
import app.devicecloud.engine.platform.ProbeCache
import app.devicecloud.engine.platform.ReadHandle
import app.devicecloud.engine.platform.RootIdentity
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.SourceEntry
import app.devicecloud.engine.platform.SourceKind
import app.devicecloud.engine.platform.SourceProbe
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.SourceRef
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.FileEntryResults
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.run.JOB_FAILURES
import app.devicecloud.engine.run.RunStuck
import app.devicecloud.engine.run.FileUploader
import app.devicecloud.engine.run.RunExecutor
import app.devicecloud.engine.run.RunOutcome
import app.devicecloud.engine.scan.DeletionDetector
import app.devicecloud.engine.scan.ScanEngine
import app.devicecloud.engine.scan.SourceScanner
import app.devicecloud.engine.schedule.RunConditions
import app.devicecloud.engine.schedule.TickResult
import app.devicecloud.engine.session.NotLinked
import app.devicecloud.engine.session.RelinkRequired
import app.devicecloud.engine.tus.BandwidthLimiter
import app.devicecloud.engine.tus.TusUploader
import app.devicecloud.engine.tus.UploadSource
import java.io.FilterInputStream
import java.io.IOException
import java.time.Instant
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicLong
import kotlin.time.Duration.Companion.hours
import kotlin.time.toKotlinDuration
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.emptyFlow
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONException
import org.json.JSONObject

/** What the slice does after the run of one Job. */
internal sealed interface JobStep {
    /** The Job is over for now, however it went: on to the next one. */
    data object Ended : JobStep

    /** Its conditions do not hold: it waits, the others go on. */
    data object Unmet : JobStep

    /** The copy of the Job is out of date: the Jobs are asked for before trying again. */
    data object Retry : JobStep

    /** This Job cannot go on for now: the others go on, and the slice waits at the end. */
    data object Failing : JobStep

    /** Nothing else is copied in this slice. */
    data class Halt(val outcome: SliceOutcome) : JobStep
}

/** [outOfTime] and [stopRequested] tell why the engine stopped: by the deadline of the slice or from outside. */
internal fun stepOf(outcome: RunOutcome, outOfTime: Boolean, stopRequested: Boolean): JobStep = when (outcome) {
    is RunOutcome.Completed, is RunOutcome.Ended, is RunOutcome.Failed, is RunOutcome.Rejected -> JobStep.Ended
    RunOutcome.Paused -> JobStep.Unmet
    RunOutcome.JobOutdated -> JobStep.Retry
    RunOutcome.Stopped -> JobStep.Halt(if (outOfTime || stopRequested) SliceOutcome.Continue else SliceOutcome.Done)
    is RunOutcome.Deferred -> JobStep.Halt(SliceOutcome.Wait(outcome.retryAfter ?: DEFAULT_DEFER))
    is RunOutcome.Interrupted -> when {
        outOfTime || stopRequested -> JobStep.Halt(SliceOutcome.Continue)
        ofOneJob(outcome.cause) -> JobStep.Failing
        else -> JobStep.Halt(interrupted(outcome.cause))
    }
}

/** The server answered, and not something that holds every Job of the Device (session, protocol or limits). */
private fun ofOneJob(cause: IOException): Boolean = cause is RunStuck ||
    (cause is ProtocolException && cause.status != null && cause.status !in OF_THE_DEVICE)

/** A server that is out, behind its proxy, says nothing about the Job: it is not counted against it. */
private fun countsAgainstTheJob(cause: IOException) = cause !is ProtocolException || cause.status !in OUTAGE

/** What follows a failure to talk to the server: nothing when only the user can mend it. */
internal fun interrupted(cause: IOException): SliceOutcome {
    val hopeless = cause is RelinkRequired || cause is NotLinked ||
        (cause is ProtocolException && cause.status == UPGRADE_REQUIRED)
    return if (hopeless) SliceOutcome.Done else SliceOutcome.Wait(null)
}

private val DEFAULT_DEFER = 1.hours
private const val UPGRADE_REQUIRED = 426
private val OF_THE_DEVICE = setOf(401, UPGRADE_REQUIRED, 429)
private val OUTAGE = 502..504

/** A Job the slice has to go through. */
private class Pending(val job: AgentJob, val trigger: RunTrigger, val conditions: RunConditions)

/**
 * One slice of the copy (app-android.md §7.3): the Job the user asked for, then the due ones, until they are over
 * or something halts the slice: a stop, its deadline or a failure to talk to the server.
 */
internal class BackupSlice(private val graph: AgentGraph) : RunSlice {
    override suspend fun run(permit: RunPermit, context: ExecutionContext): SliceOutcome {
        val link = graph.jobs.link() ?: return SliceOutcome.Done
        return coroutineScope {
            val slice = Slice(this, link, permit, context)
            try {
                slice.jobs()
            } finally {
                slice.close()
            }
        }
    }

    private inner class Slice(
        private val scope: CoroutineScope,
        private val link: ServerLink,
        private val permit: RunPermit,
        private val context: ExecutionContext,
    ) {
        private val halt = StopController()

        // The stop of the caller is seen at once, not when the forwarder gets to run.
        private val stop = StopSignal { context.stopSignal.requested().takeIf { it.value != null } ?: halt.requested() }
        private val forwarder = scope.launch(start = CoroutineStart.UNDISPATCHED) {
            halt.stop(context.stopSignal.requested().filterNotNull().first())
        }
        private var timer: Job? = null

        @Volatile
        private var outOfTime = false
        private var limits: ProtocolLimits? = null

        /** Bytes read so far of each upload in progress. */
        private val sent = ConcurrentHashMap<String, AtomicLong>()
        private val executor = executor()

        fun close() {
            forwarder.cancel()
            timer?.cancel()
        }

        suspend fun jobs(): SliceOutcome {
            val user = permit.request?.jobId
            var waiting = false
            val unmet = mutableListOf<RunConditions>()
            for (pending in queue(user)) {
                if (stop.requested().value != null) return SliceOutcome.Continue
                if (!pending.conditions.metBy(graph.conditions)) {
                    unmet += pending.conditions
                    continue
                }
                context.promoteToForeground(announcement(pending.job.id))
                armDeadline()
                if (stop.requested().value != null) return SliceOutcome.Continue
                var step = copy(pending.job, pending.trigger)
                if (step == JobStep.Retry) {
                    if (link.scheduler.refresh() == TickResult.Retry) return SliceOutcome.Wait(null)
                    val job = stored(pending.job.id)
                    step = if (job == null) JobStep.Ended else copy(job, pending.trigger)
                }
                when (step) {
                    JobStep.Ended -> if (pending.job.id == user) orderDone()
                    JobStep.Unmet -> unmet += pending.conditions
                    JobStep.Retry -> waiting = true
                    JobStep.Failing -> waiting = true
                    is JobStep.Halt -> return step.outcome
                }
            }
            return when {
                waiting -> SliceOutcome.Wait(null)
                // What all of them ask for: asking for more would delay one that could go on.
                unmet.isNotEmpty() -> SliceOutcome.ConditionsNotMet(
                    RunConditions(unmet.all { it.unmeteredNetwork }, unmet.all { it.charging }),
                )
                else -> SliceOutcome.Done
            }
        }

        /** The order of the user first; then the due Jobs, those with an open run before, by their last start. */
        private suspend fun queue(user: String?): List<Pending> {
            val asked = user?.let { id ->
                val job = stored(id)
                if (job == null) orderDone()
                graph.store.releaseStoppedRun(id)
                job?.let { Pending(it, RunTrigger.MANUAL, RunConditions.NONE) }
            }
            val due = link.scheduler.due().filter { it.job.id != user }
            val (starts, stuck) = graph.store.transaction {
                due.associate { it.job.id to runs(it.job.id).maxOfOrNull(LocalRun::startedAt) } to
                    due.map { it.job.id }.filter { config(JOB_FAILURES + it) != null }.toSet()
            }
            // The stuck ones last, so that they do not spend the time of the slice before the others.
            val ordered = due.sortedWith(
                compareBy({ it.job.id in stuck }, { it.resume == null }, { starts[it.job.id] ?: Instant.MIN }),
            )
            return listOfNotNull(asked) + ordered.map { Pending(it.job, it.trigger, it.conditions) }
        }

        private suspend fun stored(jobId: String): AgentJob? {
            val copy = graph.store.transaction { jobs().firstOrNull { it.jobId == jobId } } ?: return null
            return try {
                AgentJob.fromJson(JSONObject(copy.json))
            } catch (_: JSONException) {
                null
            }
        }

        private suspend fun orderDone() {
            permit.request?.let { graph.runGate.userRunDone(permit, it) }
        }

        private fun armDeadline() {
            if (timer != null) return
            val deadline = context.deadline ?: return
            val left = deadline.atElapsedRealtime.minus(graph.clock.elapsedRealtime()).toKotlinDuration()
            timer = scope.launch {
                graph.deadlineWait(left)
                outOfTime = true
                halt.stop(StopReason.SystemStopped)
            }
        }

        private suspend fun copy(job: AgentJob, trigger: RunTrigger): JobStep {
            val limits = limits ?: try {
                withContext(Dispatchers.IO) { link.client.getProtocol().limits }.also { limits = it }
            } catch (e: IOException) {
                return step(RunOutcome.Interrupted(e))
            }
            val progress = scope.launch { report(job.id) }
            val outcome = try {
                executor.run(job, trigger, limits, permit)
            } finally {
                progress.cancelAndJoin()
            }
            val step = step(outcome)
            count(job.id, outcome, step)
            return step
        }

        /** How many slices in a row the Job has been stuck in, for the alert of §10. */
        private suspend fun count(jobId: String, outcome: RunOutcome, step: JobStep) {
            val failed = step == JobStep.Failing && countsAgainstTheJob((outcome as RunOutcome.Interrupted).cause)
            if (!failed && step != JobStep.Ended) return
            val key = JOB_FAILURES + jobId
            try {
                graph.runGate.transaction(permit) {
                    putConfig(key, if (failed) ((config(key)?.toIntOrNull() ?: 0) + 1).toString() else null)
                }
            } catch (_: LeaseLost) {
                // Whoever holds the lease now counts its own.
            }
        }

        private fun step(outcome: RunOutcome) = stepOf(outcome, outOfTime, context.stopSignal.requested().value != null)

        private fun executor(): RunExecutor {
            val readers = graph.sourceReaders()
            val limiter = BandwidthLimiter()
            val tus = TusUploader(link.channel, limiter)
            val gate = graph.runGate
            return RunExecutor(
                protocol = link.client,
                gate = gate,
                scanner = SourceScanner(gate, graph.clock, ScanEngine(gate, graph.clock, stop)),
                detector = DeletionDetector(gate),
                scheduler = link.scheduler,
                clock = graph.clock,
                stop = stop,
                readers = { source -> readers.firstOrNull { it.accepts(source.clientPath) } ?: NobodyReads },
                conditions = graph.conditions,
                files = object : FileUploader {
                    override fun upload(
                        request: UploadRequest,
                        source: UploadSource,
                        stop: StopSignal,
                        onLocation: (String) -> Unit,
                    ): UploadOutcome {
                        val count = AtomicLong()
                        sent[request.uploadId] = count
                        return tus.upload(request, counted(source, count), stop, onLocation)
                    }

                    override fun abandon(request: UploadRequest, stop: StopSignal) = tus.abandon(request, stop)
                },
                limiter = limiter,
            )
        }

        private suspend fun report(jobId: String) {
            var last = announcement(jobId)
            while (true) {
                graph.progressWait()
                val now = graph.store.transaction { progressOf(jobId) } ?: continue
                if (now != last) {
                    context.reportProgress(now)
                    last = now
                }
            }
        }

        /** From the entries of the open run; totals are not known until it uploads. */
        private fun StateTransaction.progressOf(jobId: String): RunProgress? {
            val run = unfinishedRuns().firstOrNull { it.jobId == jobId } ?: return null
            val uploading = run.phase == RunPhase.Uploading || run.phase == RunPhase.Completing
            var files = 0L
            var filesDone = 0L
            var bytes = 0L
            var bytesDone = 0L
            var after: Long? = null
            do {
                val page = runEntries(run.id, after, PAGE)
                for (entry in page) {
                    if (entry.kind != PlanItemKind.File || (uploading && entry.uploadId == null)) continue
                    val size = entry.size ?: 0
                    files++
                    bytes += size
                    if (entry.result != FileEntryResults.UPLOAD) {
                        filesDone++
                        bytesDone += size
                    } else {
                        bytesDone += minOf(sent[entry.uploadId]?.get() ?: 0, size)
                    }
                }
                after = page.lastOrNull()?.seq
            } while (page.size >= PAGE)
            return if (uploading) {
                RunProgress(jobId, run.phase, filesDone, files, bytesDone, bytes)
            } else {
                RunProgress(jobId, run.phase, files, null, 0, null)
            }
        }
    }
}

private const val PAGE = 500

private fun announcement(jobId: String) = RunProgress(jobId, RunPhase.Scanning, 0, null, 0, null)

/** [count] follows the position in the file of what the upload reads. */
private fun counted(source: UploadSource, count: AtomicLong) = UploadSource { offset ->
    count.set(offset)
    object : FilterInputStream(source.open(offset)) {
        override fun read(): Int = super.read().also { if (it >= 0) count.incrementAndGet() }

        override fun read(b: ByteArray, off: Int, len: Int): Int =
            super.read(b, off, len).also { if (it > 0) count.addAndGet(it.toLong()) }
    }
}

/** A source whose `clientPath` no reader takes: an issue of the source, not a failure of the slice. */
private object NobodyReads : SourceReader {
    override val kind = SourceKind.Path

    override fun accepts(clientPath: String) = true

    override suspend fun probe(source: SourceRef, baseline: RootIdentity?): SourceProbe = SourceProbe.NotFound

    override fun enumerate(source: SourceRef): Flow<SourceEntry> = emptyFlow()
    override suspend fun confirmMissing(
        source: SourceRef,
        folder: String,
        names: Set<String>,
        probe: ProbeCache,
    ): Map<String, MissingCheck> = names.associateWith { MissingCheck.Unknown }

    override suspend fun openRead(source: SourceRef, relativePath: String): ReadHandle =
        throw IOException("No reader takes this source")
}
