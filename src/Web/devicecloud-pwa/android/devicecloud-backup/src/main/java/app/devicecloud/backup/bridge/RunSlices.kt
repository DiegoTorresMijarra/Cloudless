package app.devicecloud.backup.bridge

import android.util.Log
import app.devicecloud.engine.gate.LeaseLost
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import android.app.job.JobParameters
import androidx.work.WorkInfo
import app.devicecloud.engine.platform.Deadline
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.ExecutionContext
import app.devicecloud.engine.platform.PendingUserRun
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.RunRequest
import app.devicecloud.engine.platform.RunRequestReason
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.schedule.RunConditions
import java.time.Instant
import kotlin.time.Duration
import kotlin.time.Duration.Companion.hours
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds
import kotlin.time.toJavaDuration
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

/** The work of one slice of `devicecloud-run`; the engine brings it (0240). */
internal fun interface RunSlice {
    suspend fun run(permit: RunPermit, context: ExecutionContext): SliceOutcome
}

internal sealed interface SliceOutcome {
    data object Done : SliceOutcome
    data object Continue : SliceOutcome
    data class Wait(val retryAfter: Duration?) : SliceOutcome
    data class ConditionsNotMet(val conditions: RunConditions) : SliceOutcome
}

/** The figures of app-android.md §15 that the platform applies. */
internal object SliceLimits {
    /** The wake lock of «copy now» never outlasts the daily quota of a `dataSync` service. */
    val CopyNowWakeLockLimit = 6.hours

    val SliceMaxDuration = 8.minutes
    val OnTimeoutStopBudget = 5.seconds

    /** The window of the daily quota of `dataSync` (API 35+). */
    val ForegroundQuotaWindow = 24.hours

    /** With a backoff of 30 s, the last one waits 4 min: less than the interval of the tick. */
    const val RetryAttempts = 4
    val ConditionRecheckInterval = 60.seconds

    /** A network failure without a time limit has no backoff of WorkManager to wait for. */
    val UnlimitedRetryDelay = 30.seconds
}

private const val TIMED_OUT_AT = "foreground.timedOutAt"

/**
 * The daily quota of `dataSync` (§7.3). WorkManager swallows the refusal of a foreground service once it is spent,
 * so the timeout is what tells, until a day later or until the app is on screen, which gives the quota back.
 */
internal suspend fun EngineStateStore.foregroundTimedOut(clock: EngineClock) =
    transaction { putConfig(TIMED_OUT_AT, clock.wallNow().toString()) }

internal suspend fun EngineStateStore.forgetForegroundTimeout() =
    transaction { if (config(TIMED_OUT_AT) != null) putConfig(TIMED_OUT_AT, null) }

internal suspend fun EngineStateStore.foregroundQuotaSpent(clock: EngineClock): Boolean {
    val at = transaction { config(TIMED_OUT_AT) } ?: return false
    // Both ways: a clock set back must not hold the foreground for longer than a day.
    val since = java.time.Duration.between(Instant.parse(at), clock.wallNow()).abs()
    return since < SliceLimits.ForegroundQuotaWindow.toJavaDuration()
}

/** The stops of the slices in progress, for «Detener» and `unlink`, which come from outside them (§7.5). */
internal class RunControl {
    private val open = mutableSetOf<StopController>()

    fun open(): StopController = StopController().also { synchronized(open) { open += it } }

    fun close(stop: StopController): Unit = synchronized(open) { open -= stop }

    fun stop(reason: StopReason) = synchronized(open) { open.toList() }.forEach { it.stop(reason) }
}

/** What the engine has to know of the Job in progress. */
internal data class JobInfo(val name: String, val conditions: RunConditions)

/** Where a slice runs: a work, a foreground service or a user-initiated job. */
internal interface SliceHost {
    /** False when the slice stays limited. */
    suspend fun promote(progress: RunProgress, jobName: String?): Boolean

    /** The progress of a slice that was promoted. */
    fun update(progress: RunProgress, jobName: String?)

    /** Takes back a notification published as the stop arrived; that of a live service stays. */
    fun withdraw() {}
}

/** What has to be enqueued after a slice; [retry] is the backoff of a network failure (§13). */
internal data class SliceEnd(val next: RunRequest? = null, val retry: Boolean = false)

internal class SliceRunner(
    private val gate: RunGate,
    private val slice: RunSlice,
    private val device: DeviceConditions,
    private val clock: EngineClock,
    private val job: suspend (jobId: String) -> JobInfo?,
    private val heartbeatWait: suspend (java.time.Duration) -> Unit = { delay(it.toMillis()) },
    private val recheckWait: suspend (Duration) -> Unit = { delay(it) },
    private val stopBudget: Duration = SliceLimits.OnTimeoutStopBudget,
    /** Holds what «Detener» leaves open, a run that was being opened too. */
    private val userStopped: suspend () -> Unit = {},
    /** The daily quota of `dataSync` is spent. */
    private val foregroundTimedOut: suspend () -> Unit = {},
    /** What the shell shows of the slice, in the foreground or not. */
    private val onProgress: (RunProgress) -> Unit = {},
    /** The one point after the lease is freed, however the slices ended. */
    private val onClosed: suspend () -> Unit = {},
) {
    /**
     * Runs slices while the lease of [permit] has work, and always frees it. [limit] is null for a run without a
     * time limit, and [workConditions] are those of the work that carries it. Cancelled, it asks the engine to stop
     * for [cancelReason] and gives it [stopBudget] to reach a safe point.
     */
    suspend fun run(
        permit: RunPermit,
        host: SliceHost,
        stop: StopController,
        limit: Duration?,
        workConditions: RunConditions = RunConditions.NONE,
        cancelReason: () -> StopReason = { StopReason.SystemStopped },
    ): SliceEnd {
        // Apart from the caller, so that its cancellation does not cut the slice off before a safe point.
        val apart = CoroutineScope(currentCoroutineContext().minusKey(Job) + SupervisorJob() + logged)
        // Not part of the slices: the lease is renewed for as long as the engine may still be writing.
        val heartbeat = apart.launch {
            try {
                gate.keepAlive(permit, heartbeatWait)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                Log.w("DeviceCloud", "The lease of the run cannot be renewed: ${e.javaClass.simpleName}")
            }
            // It returns when the lease is another's, or nobody can tell: two Executions must never run at once.
            stop.stop(StopReason.SystemStopped)
        }
        val running = apart.async { Run(host, stop, limit, workConditions).slices(permit) }
        try {
            return running.await()
        } catch (e: CancellationException) {
            if (!currentCoroutineContext().isActive) {
                stop.stop(cancelReason())
                withContext(NonCancellable) {
                    if (stop.requested().value == StopReason.ForegroundTimeout) foregroundTimedOut()
                    if (withTimeoutOrNull(stopBudget) { running.join() } == null) running.cancelAndJoin()
                }
            }
            throw e
        } finally {
            withContext(NonCancellable) {
                heartbeat.cancelAndJoin()
                gate.release(permit)
                onClosed()
            }
        }
    }

    private class Orders(val untried: PendingUserRun?, val left: Boolean)

    /** What the user asked for by hand does not wait for the conditions of anything else. */
    private fun SliceEnd.withoutConditions() =
        copy(next = next?.copy(requiresUnmeteredNetwork = false, requiresCharging = false))

    /** One run: what it asks of the Device and what its notification shows. It is the context of its slices. */
    private inner class Run(
        private val host: SliceHost,
        private val stop: StopController,
        private val limit: Duration?,
        private val workConditions: RunConditions,
    ) : ExecutionContext {
        private val end = limit?.let { Deadline(clock.elapsedRealtime() + it.toJavaDuration()) }

        /** A run without a time limit is in the foreground from the start. */
        @Volatile
        private var promoted = limit == null

        @Volatile
        private var current: Pair<String, JobInfo?>? = null

        @Volatile
        private var paused = false
        private var userJobId: String? = null

        override val deadline: Deadline? get() = if (promoted) null else end
        override val stopSignal get() = stop

        override suspend fun promoteToForeground(progress: RunProgress): Boolean {
            watch(progress.jobId)
            // Stopped, nothing is published again: a notification posted now would stay for ever.
            if (!promoted && !stopped) promoted = host.promote(progress, current?.second?.name)
            return promoted
        }

        override suspend fun reportProgress(progress: RunProgress) {
            watch(progress.jobId)
            onProgress(progress)
            if (!promoted || stopped) return
            host.update(progress, current?.second?.name)
            if (stopped) host.withdraw()
        }

        private val stopped get() = stop.requested().value != null

        suspend fun slices(first: RunPermit): SliceEnd = coroutineScope {
            val conditions = launch {
                while (true) {
                    recheckWait(SliceLimits.ConditionRecheckInterval)
                    pauseIfUnmet()
                }
            }
            try {
                var permit = first
                var next: SliceEnd? = null
                val attempted = mutableSetOf<PendingUserRun>()
                while (next == null) {
                    userJobId = permit.request?.jobId
                    current = null
                    val outcome = try {
                        slice.run(permit, this@Run)
                    } catch (e: CancellationException) {
                        throw e
                    } catch (e: Exception) {
                        forget(permit)
                        throw e
                    }
                    val halted = stop.requested().value
                    attempted += listOfNotNull(permit.request)
                    when {
                        halted == StopReason.UserStopped || halted == StopReason.Unlinked -> {
                            val byUser = halted == StopReason.UserStopped
                            if (byUser) userStopped()
                            forget(permit)
                            // What was asked for after the stop is not stopped by it, and found the gate taken.
                            val later = byUser && orders(permit, emptySet(), closing = true).left
                            next = if (later) continuation(Duration.ZERO, RunConditions.NONE) else SliceEnd()
                        }
                        // Stopped by the system with work left: the order stays for whoever goes on with it.
                        halted != null && !paused -> next = continuation((outcome as? SliceOutcome.Wait)?.retryAfter)
                        outcome == SliceOutcome.Done && !paused -> {
                            forget(permit)
                            val pending = gate.releaseOrNext(permit)
                            if (pending == null) next = SliceEnd() else permit = permit.copy(request = pending)
                        }
                        else -> {
                            next = when {
                                paused -> continuation(SliceLimits.ConditionRecheckInterval)
                                outcome == SliceOutcome.Continue ->
                                    if (limit != null && !promoted) continuation(null) else null
                                outcome is SliceOutcome.Wait ->
                                    if (outcome.retryAfter == null && limit != null) SliceEnd(retry = true)
                                    else continuation(outcome.retryAfter ?: SliceLimits.UnlimitedRetryDelay)
                                else -> continuation(
                                    SliceLimits.ConditionRecheckInterval,
                                    (outcome as SliceOutcome.ConditionsNotMet).conditions,
                                )
                            }
                            val outOfTime = outcome == SliceOutcome.Continue && next != null && !paused
                            val order = orders(permit, attempted, closing = next != null)
                            when {
                                order.untried == null || outOfTime -> if (order.left) next = next?.withoutConditions()
                                paused -> next = continuation(Duration.ZERO, RunConditions.NONE)
                                else -> {
                                    permit = permit.copy(request = order.untried)
                                    next = null
                                }
                            }
                        }
                    }
                }
                next
            } finally {
                conditions.cancel()
            }
        }

        /**
         * The orders noted meanwhile: the oldest this run has not tried, and whether any is left. With none to try
         * and [closing], the gate is freed in the same transaction, so no order slips in between.
         */
        private suspend fun orders(permit: RunPermit, attempted: Set<PendingUserRun>, closing: Boolean): Orders = try {
            gate.transaction(permit) {
                val pending = pendingUserRuns()
                val untried = pending.firstOrNull { it !in attempted }
                if (untried == null && closing) putRunLease(null)
                Orders(untried, pending.isNotEmpty())
            }
        } catch (e: LeaseLost) {
            Orders(null, false)
        }

        private suspend fun forget(permit: RunPermit) {
            permit.request?.let { gate.userRunDone(permit, it) }
        }

        private fun continuation(
            delay: Duration?,
            conditions: RunConditions = current?.second?.conditions ?: workConditions,
        ): SliceEnd {
            return SliceEnd(
                RunRequest(
                    jobId = null,
                    reason = RunRequestReason.Continuation,
                    requiresUnmeteredNetwork = conditions.unmeteredNetwork,
                    requiresCharging = conditions.charging,
                    initialDelay = delay?.toJavaDuration() ?: java.time.Duration.ZERO,
                ),
            )
        }

        /** The conditions of a Job are checked as soon as it shows up, and then by the clock. */
        private suspend fun watch(jobId: String) {
            if (current?.first == jobId) return
            val info = job(jobId)
            // What the user asked for by hand skips the conditions.
            current = jobId to if (jobId == userJobId) info?.copy(conditions = RunConditions.NONE) else info
            pauseIfUnmet()
        }

        private fun pauseIfUnmet() {
            val conditions = current?.second?.conditions ?: return
            if (stop.requested().value != null || conditions.metBy(device)) return
            paused = true
            stop.stop(StopReason.SystemStopped)
        }
    }
}

/** WorkManager's stop reason of a work as the engine knows it (§7.5). */
internal fun workStopReason(stopReason: Int): StopReason =
    if (stopReason == WorkInfo.STOP_REASON_FOREGROUND_SERVICE_TIMEOUT) StopReason.ForegroundTimeout
    else StopReason.SystemStopped

/** JobScheduler's stop reason of the user-initiated job as the engine knows it. */
internal fun jobStopReason(stopReason: Int): StopReason =
    if (stopReason == JobParameters.STOP_REASON_USER) StopReason.UserStopped else StopReason.SystemStopped
