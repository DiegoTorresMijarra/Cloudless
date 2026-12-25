package app.devicecloud.backup.bridge

import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.BackgroundScheduler
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.ExecutionContext
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.RunRequest
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.schedule.RunConditions
import kotlin.time.Duration
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds
import kotlinx.coroutines.delay

/** The work of one slice of `devicecloud-run`; the engine brings it (0240). */
internal fun interface RunSlice {
    suspend fun run(permit: RunPermit, context: ExecutionContext): SliceOutcome
}

internal sealed interface SliceOutcome {
    data object Done : SliceOutcome
    data object Continue : SliceOutcome
    data class Wait(val retryAfter: Duration?) : SliceOutcome
    data object ConditionsNotMet : SliceOutcome
}

/** The figures of app-android.md §15 that the platform applies. */
internal object SliceLimits {
    val SliceMaxDuration = 8.minutes
    val OnTimeoutStopBudget = 5.seconds
    val ConditionRecheckInterval = 60.seconds
}

/** The stop of the slice in progress, for «Detener» and `unlink`, which come from outside it (§7.5). */
internal class RunControl {
    fun open(): StopController = StopController()

    fun close(stop: StopController) = Unit

    fun stop(reason: StopReason) = Unit
}

/** What the engine has to know of the Job in progress. */
internal data class JobInfo(val name: String, val conditions: RunConditions)

/** Where a slice runs: a work, a foreground service or a user-initiated job. */
internal interface SliceHost {
    /** False when the slice stays limited. */
    suspend fun promote(progress: RunProgress, jobName: String?): Boolean

    /** The progress of a slice that was promoted. */
    fun update(progress: RunProgress, jobName: String?)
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
    ): SliceEnd = SliceEnd()
}

/** WorkManager's stop reason of a work as the engine knows it (§7.5). */
internal fun workStopReason(stopReason: Int): StopReason = StopReason.SystemStopped

/** JobScheduler's stop reason of the user-initiated job as the engine knows it. */
internal fun jobStopReason(stopReason: Int): StopReason = StopReason.SystemStopped
