package app.devicecloud.engine.schedule

import app.devicecloud.engine.platform.BackgroundScheduler
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.JobCopy
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.platform.RunRequest
import app.devicecloud.engine.platform.RunRequestReason
import app.devicecloud.engine.platform.Severity
import app.devicecloud.engine.platform.SourceState
import app.devicecloud.engine.platform.StateTransaction
import app.devicecloud.engine.platform.StatusNote
import app.devicecloud.engine.run.JOB_FAILURES
import app.devicecloud.engine.protocol.JobsResult
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentSchedule
import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.protocol.v1.ScheduleKind
import app.devicecloud.engine.session.CredentialNotLoaded
import app.devicecloud.engine.session.LinkOutcomeUnknown
import app.devicecloud.engine.session.NotLinked
import app.devicecloud.engine.session.RelinkRequired
import app.devicecloud.engine.session.SESSION_DEVICE
import app.devicecloud.engine.session.SessionState
import java.io.IOException
import java.time.DateTimeException
import java.time.Duration
import java.util.concurrent.atomic.AtomicInteger
import java.time.Instant
import java.time.ZoneId
import kotlin.time.toJavaDuration
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONException
import org.json.JSONObject

/** A Job whose run is due; [resume] is the unfinished run to continue. */
data class DueJob(
    val job: AgentJob,
    val trigger: RunTrigger,
    val kind: RunKind,
    val dueAt: Instant,
    val resume: LocalRun? = null,
) {
    /** What has to hold to open or go on with this run; a requested or manual one skips the conditions. */
    val conditions: RunConditions
        get() = if (trigger == RunTrigger.MANUAL) {
            RunConditions.NONE
        } else {
            RunConditions(job.schedule.wifiOnly, job.schedule.chargingOnly)
        }
}

enum class TickResult {
    Done,
    /** The server could not be reached: the work is retried with backoff (§13). */
    Retry,
}

/**
 * «Detener» (§7.5): the unfinished runs stay open, and each goes on at the next pauta of its Job, with its
 * conditions, or with «Copiar ahora».
 */
suspend fun EngineStateStore.holdStoppedRuns(clock: EngineClock) {
    val now = clock.wallNow().toString()
    transaction { unfinishedRuns().forEach { putConfig(STOPPED_AT + it.jobId, now) } }
}

/** The user asked for the Job again: its stopped run goes on at once. */
suspend fun EngineStateStore.releaseStoppedRun(jobId: String) {
    transaction { putConfig(STOPPED_AT + jobId, null) }
}

private const val STOPPED_AT = "scheduler.stoppedAt:"

/** The stop of the user is over: the run it held went on or ended. */
internal fun StateTransaction.forgetStop(jobId: String) = putConfig(STOPPED_AT + jobId, null)

/**
 * When the Jobs of the Device run (app-android.md §7.1): asks for them, keeps the copy and enqueues the work of the
 * due ones. It opens no run. A process may be new on every tick, so everything it remembers is in the store.
 */
class Scheduler(
    private val store: EngineStateStore,
    private val clock: EngineClock,
    private val getJobs: (etag: String?) -> JobsResult,
    private val sessionState: suspend () -> SessionState,
    private val background: BackgroundScheduler,
    private val appVersion: String,
    private val device: DeviceConditions? = null,
) {
    /** One pass of the periodic tick. */
    suspend fun tick(): TickResult = pass(asked = false) {}

    /** The pass the app asks for (`refreshJobs`): it also asks a server that said the app is too old. */
    suspend fun refresh(onAnswered: suspend (sourcePaths: Set<String>) -> Unit = {}): TickResult = pass(asked = true, onAnswered)

    /** The due Jobs of the copy at hand, the earliest first. */
    suspend fun due(): List<DueJob> = store.transaction {
        val now = clock.wallNow()
        jobs().mapNotNull { evaluate(it, now) }.sortedWith(compareBy<DueJob> { it.dueAt }.thenBy { it.job.id })
    }

    /** No run is opened until [retryAfter] has passed (`run_limit_exceeded`, `429`). */
    suspend fun defer(retryAfter: kotlin.time.Duration?) = store.transaction { hold(RUN_HOLD, retryAfter?.toJavaDuration()) }

    /** The upload limit of the Device as of the last answer of Jobs, in bytes per second; null without one. */
    suspend fun uploadBandwidthLimit(): Long? =
        store.transaction { config(UPLOAD_LIMIT)?.toLongOrNull()?.takeIf { it > 0 } }

    /** The server accepted the run of the Job: its request to run is spent. */
    suspend fun runOpened(jobId: String) = store.transaction {
        forgetStop(jobId)
        val copies = jobs()
        val spent = copies.map { copy ->
            val json = if (copy.jobId == jobId) json(copy.json) else null
            if (json?.optBoolean("runRequested") == true) copy.copy(json = json.put("runRequested", false).toString()) else copy
        }
        if (spent != copies) {
            replaceJobs(spent)
            // The next answer has to bring the list again, whatever the server thinks of the request.
            putConfig(ETAG, null)
        }
    }

    private suspend fun pass(
        asked: Boolean,
        onAnswered: suspend (Set<String>) -> Unit,
    ): TickResult = turn.withLock {
        val state = try {
            sessionState()
        } catch (_: CredentialNotLoaded) {
            return@withLock TickResult.Retry
        }
        val mayAsk = state == SessionState.Active || state == SessionState.CredentialNotPersisted ||
            (asked && state == SessionState.ProtocolUnsupported)
        if (!mayAsk || (!asked && tooOld()) || store.transaction { held(QUERY_HOLD) }) return@withLock TickResult.Done

        // Without an answer nothing is enqueued: a run cannot be opened without the server either.
        // The answer is of the Device linked now: once that one has changed, it is worth nothing.
        val askedIn = generation.get()
        val asker = store.transaction { config(SESSION_DEVICE) }
        val result = try {
            val etag = store.transaction { if (jobs().isEmpty()) null else config(ETAG) }
            withContext(Dispatchers.IO) { getJobs(etag) }
        } catch (_: RelinkRequired) {
            return@withLock TickResult.Done
        } catch (_: NotLinked) {
            return@withLock TickResult.Done
        } catch (_: LinkOutcomeUnknown) {
            return@withLock TickResult.Done
        } catch (_: CredentialUnreadable) {
            return@withLock TickResult.Done
        } catch (_: CredentialNotLoaded) {
            return@withLock TickResult.Retry
        } catch (e: ProtocolException) {
            return@withLock writing.withLock {
                if (stillLinked(asker, askedIn)) refused(e) else TickResult.Done
            }
        } catch (_: IOException) {
            return@withLock TickResult.Retry
        }

        writing.withLock {
            if (stillLinked(asker, askedIn)) {
                store.transaction {
                    deleteStatusNote(PROTOCOL_NOTE)
                    putConfig(QUERY_HOLD, null)
                    if (result is JobsResult.Modified) keep(result)
                }
                enqueue()
                sourcePaths()?.let { onAnswered(it) }
            }
        }
        TickResult.Done
    }

    /** The `clientPath` of every source of the copy; null when some Job cannot be read, as they are then not all known. */
    private suspend fun sourcePaths(): Set<String>? = store.transaction {
        try {
            jobs().flatMapTo(mutableSetOf()) { copy -> AgentJob.fromJson(JSONObject(copy.json)).sources.map { it.clientPath } }
        } catch (_: JSONException) {
            null
        } catch (_: ProtocolException) {
            null
        }
    }

    /** Call it holding [writing]: only then does the answer stay true while it is written. */
    private suspend fun stillLinked(asker: String?, askedIn: Int): Boolean =
        generation.get() == askedIn && store.transaction { config(SESSION_DEVICE) } == asker

    private suspend fun refused(error: ProtocolException): TickResult {
        if (error.status == UPGRADE_REQUIRED) {
            val detail = JSONObject().put("appVersion", appVersion)
            store.transaction { putStatusNote(StatusNote(PROTOCOL_NOTE, Severity.Error, detail.toString(), clock.wallNow())) }
            return TickResult.Done
        }
        val retryAfter = error.retryAfter?.toJavaDuration()
        if (retryAfter != null) {
            store.transaction { hold(QUERY_HOLD, retryAfter) }
            return TickResult.Done
        }
        val status = error.status ?: return TickResult.Done
        return if (status >= 500 || status == TOO_MANY_REQUESTS) TickResult.Retry else TickResult.Done
    }

    /** A `426` is remembered until the app changes or a day has passed: the server may be rolled back. */
    private suspend fun tooOld(): Boolean = store.transaction {
        val note = statusNotes().firstOrNull { it.key == PROTOCOL_NOTE } ?: return@transaction false
        val age = Duration.between(note.at, clock.wallNow())
        json(note.json)?.optString("appVersion") == appVersion && !age.isNegative && age < PROTOCOL_RECHECK
    }

    private fun StateTransaction.keep(result: JobsResult.Modified) {
        val now = clock.wallNow()
        val before = jobs().map { it.jobId }.toSet()
        val copies = result.value.jobs.map { JobCopy(it.id, it.revision.toLong(), it.enabled, it.toJson().toString(), now) }
        // The limit of runs belongs to the Device that was linked then.
        val device = result.value.deviceId
        if (config(DEVICE).let { it != null && it != device }) putConfig(RUN_HOLD, null)
        putConfig(DEVICE, device)
        putConfig(UPLOAD_LIMIT, result.value.device?.uploadBandwidthLimitBytesPerSecond?.toString())
        val ids = copies.map { it.jobId }.toSet()
        (ids - before).forEach {
            putConfig(REGISTERED + it, now.toString())
            putConfig(CLOCK_ANCHOR + it, null)
        }
        (before - ids).forEach {
            putConfig(REGISTERED + it, null)
            putConfig(CLOCK_ANCHOR + it, null)
            putConfig(STOPPED_AT + it, null)
            putConfig(JOB_FAILURES + it, null)
        }
        replaceJobs(copies)
        putConfig(ETAG, result.etag)

        val skew = Duration.between(result.value.serverTime, now).abs()
        if (skew > CLOCK_SKEW) {
            val detail = JSONObject().put("seconds", skew.seconds)
            putStatusNote(StatusNote(CLOCK_NOTE, Severity.Warning, detail.toString(), now))
        } else {
            deleteStatusNote(CLOCK_NOTE)
        }
    }

    /**
     * One work for all the due Jobs, with the conditions of one of them: the work picks the Jobs and checks the
     * conditions of each. A requested or manual run skips them.
     */
    private suspend fun enqueue() {
        if (store.transaction { held(RUN_HOLD) }) return
        val due = due()
        if (due.isEmpty()) return
        val skips = due.any { it.trigger == RunTrigger.MANUAL }
        val conditions = conditionsOfTheWork(due)
        background.enqueueRun(
            RunRequest(
                jobId = null,
                reason = if (skips) RunRequestReason.RunRequested else RunRequestReason.Schedule,
                requiresUnmeteredNetwork = conditions.unmeteredNetwork,
                requiresCharging = conditions.charging,
            ),
        )
    }

    /**
     * The least demanding conditions that are really those of a Job: a mix of two Jobs would let the work run when
     * neither may copy. Of those that do not include one another, one the Device meets now goes first.
     */
    private fun conditionsOfTheWork(due: List<DueJob>): RunConditions {
        val all = due.map { it.conditions }.distinct()
        // Waiting for Wi-Fi goes before waiting to be plugged in.
        val least = all.filter { set -> all.none { it != set && set.includes(it) } }.sortedBy { it.charging }
        return least.firstOrNull { device != null && it.metBy(device) } ?: least.first()
    }

    private fun StateTransaction.evaluate(copy: JobCopy, now: Instant): DueJob? {
        val job = try {
            AgentJob.fromJson(JSONObject(copy.json))
        } catch (_: JSONException) {
            return null
        } catch (_: ProtocolException) {
            return null
        }
        if (!job.enabled) return null
        val runs = runs(job.id)
        runs.firstOrNull { !it.phase.isFinal }?.let { open ->
            val trigger = RunTrigger.entries.firstOrNull { it.wire == open.trigger } ?: RunTrigger.SCHEDULED
            val stopped = instant(config(STOPPED_AT + job.id))?.takeIf { it <= now + CLOCK_SKEW }
            if (stopped == null || job.runRequested) return DueJob(job, trigger, open.kind, open.startedAt, open)
            // Stopped by the user: it goes on as any run of the pauta, with the conditions of its Job.
            val at = next(job.schedule, stopped)?.takeIf { it <= now } ?: return null
            return DueJob(job, RunTrigger.SCHEDULED, open.kind, at, open)
        }

        val lastStart = runs.maxOfOrNull { it.startedAt }
        val reconcile = reconciliationDueAt(job, sourceStates(job.id), copy.receivedAt, now)
        val kind = if (reconcile != null && reconcile <= now) RunKind.FullVerify else RunKind.Normal
        if (job.runRequested) return DueJob(job, RunTrigger.MANUAL, kind, copy.receivedAt)

        val anchor = anchor(job.id, runs, copy.receivedAt, now)
        val scheduled = next(job.schedule, anchor)?.takeIf { it <= now }
        // A reconciliation has one attempt of its own; after a failed one it goes with the pauta.
        val alone = reconcile.takeIf { kind == RunKind.FullVerify && !(lastStart != null && it!! < lastStart) }
        val dueAt = listOfNotNull(scheduled, alone).minOrNull() ?: return null
        return DueJob(job, RunTrigger.SCHEDULED, kind, dueAt)
    }

    /**
     * The start of the last run, or when the Job became known. One in the future is a clock that was set back: counting
     * starts again from the moment it is noticed, so the Job is neither blocked until that date nor due on every tick.
     */
    private fun StateTransaction.anchor(jobId: String, runs: List<LocalRun>, receivedAt: Instant, now: Instant): Instant {
        val limit = now + CLOCK_SKEW
        val latest = runs.maxOfOrNull { it.startedAt } ?: instant(config(REGISTERED + jobId)) ?: receivedAt
        if (latest <= limit) return latest
        val noticed = instant(config(CLOCK_ANCHOR + jobId))?.takeIf { it <= limit }
            ?: now.also { putConfig(CLOCK_ANCHOR + jobId, it.toString()) }
        val since = runs.map { it.startedAt }.filter { it <= limit }.maxOrNull()
        return if (since != null && since > noticed) since else noticed
    }

    /** Null when the pauta cannot be evaluated: only that Job is left out. */
    private fun next(schedule: AgentSchedule, anchor: Instant): Instant? {
        val earliest = anchor + MIN_PERIOD
        return when (schedule.kind) {
            ScheduleKind.INTERVAL -> schedule.intervalMinutes?.takeIf { it > 0 }
                ?.let { maxOf(anchor + Duration.ofMinutes(it.toLong()), earliest) }
            ScheduleKind.CRON -> {
                val cron = CronSchedule.parse(schedule.cron) ?: return null
                val zone = try {
                    ZoneId.of(schedule.timeZone)
                } catch (_: DateTimeException) {
                    return null
                }
                // Firings closer than the period count from the previous run, as every 15 minutes.
                cron.nextAfter(anchor, zone)?.let { maxOf(it, earliest) }
            }
        }
    }

    private fun reconciliationDueAt(job: AgentJob, states: List<SourceState>, receivedAt: Instant, now: Instant): Instant? =
        job.sources.mapIndexedNotNull { position, source ->
            val candidates = states.filter { it.clientPath == source.clientPath }
            // A source without state is new: it has no index to reconcile.
            val state = candidates.firstOrNull { it.sourcePosition == position }
                ?: candidates.firstOrNull { it.sourceName == source.name }
                ?: return@mapIndexedNotNull null
            val changed = state.fullVerifyRequired || state.sourceName != source.name ||
                state.deviceRootNodeId != job.deviceRootNodeId
            // A date in the future is a clock that was set back: reconcile rather than wait for it.
            val last = state.lastFullVerifyAt?.takeIf { it <= now + CLOCK_SKEW }
            if (changed || last == null) receivedAt else last + FULL_VERIFY_INTERVAL
        }.minOrNull()

    /**
     * A wait asked by the server, measured with the monotonic clock so that setting the time neither shortens nor
     * lengthens it, and with the wall clock after a reboot, which starts the monotonic one again.
     */
    private fun StateTransaction.hold(key: String, wait: Duration?) {
        val length = (wait ?: DEFAULT_HOLD).coerceAtMost(MAX_HOLD)
        putConfig(
            key,
            JSONObject()
                .put("until", (clock.wallNow() + length).toString())
                .put("elapsed", clock.elapsedRealtime().toMillis())
                .put("length", length.toMillis())
                .toString(),
        )
    }

    private fun StateTransaction.held(key: String): Boolean {
        val hold = config(key)?.let { json(it) } ?: return false
        val elapsed = clock.elapsedRealtime().toMillis()
        val since = hold.optLong("elapsed")
        val length = hold.optLong("length")
        val over = if (elapsed >= since) {
            elapsed - since >= length
        } else {
            elapsed >= length || instant(hold.optString("until"))?.let { clock.wallNow() >= it } != false
        }
        if (over) putConfig(key, null)
        return !over
    }

    private fun json(text: String): JSONObject? = try {
        JSONObject(text)
    } catch (_: JSONException) {
        null
    }

    private fun instant(text: String?): Instant? = try {
        text?.let(Instant::parse)
    } catch (_: DateTimeException) {
        null
    }

    companion object {
        val MIN_PERIOD: Duration = Duration.ofMinutes(15)
        val FULL_VERIFY_INTERVAL: Duration = Duration.ofDays(7)
        val CLOCK_SKEW: Duration = Duration.ofMinutes(5)

        /** When the server asks to wait without saying how long. */
        private val DEFAULT_HOLD: Duration = Duration.ofHours(1)
        private val MAX_HOLD: Duration = Duration.ofHours(24)
        private val PROTOCOL_RECHECK: Duration = Duration.ofDays(1)

        private const val ETAG = "scheduler.jobsEtag"

        private const val UPLOAD_LIMIT = "scheduler.uploadBandwidthLimit"
        private const val DEVICE = "scheduler.deviceId"
        private const val REGISTERED = "scheduler.registeredAt:"
        private const val CLOCK_ANCHOR = "scheduler.clockAnchor:"
        private const val RUN_HOLD = "scheduler.runHold"
        private const val QUERY_HOLD = "scheduler.queryHold"
        private const val PROTOCOL_NOTE = "protocolUnsupported"
        private const val CLOCK_NOTE = "clockSkew"
        private const val UPGRADE_REQUIRED = 426
        private const val TOO_MANY_REQUESTS = 429

        /** Forgets what was asked, counted and waited for on behalf of an account. Call before its Jobs are deleted. */
        internal fun StateTransaction.forgetSchedule() {
            jobs().forEach {
                putConfig(REGISTERED + it.jobId, null)
                putConfig(CLOCK_ANCHOR + it.jobId, null)
                putConfig(JOB_FAILURES + it.jobId, null)
                forgetStop(it.jobId)
            }
            listOf(ETAG, UPLOAD_LIMIT, DEVICE, RUN_HOLD, QUERY_HOLD).forEach { putConfig(it, null) }
        }

        /** The tick and `refreshJobs` share the process: one pass at a time. */
        private val turn = Mutex()

        /** Held while the answer of a pass is written, never while it travels: that may take minutes of retries. */
        private val writing = Mutex()
        private val generation = AtomicInteger()

        /**
         * Runs [block] with no answer of the Jobs being written, so that none writes over what [block] leaves; the
         * answers of the queries already under way are dropped.
         */
        suspend fun <T> withoutPassWrites(block: suspend () -> T): T = writing.withLock {
            generation.incrementAndGet()
            block()
        }
    }
}
