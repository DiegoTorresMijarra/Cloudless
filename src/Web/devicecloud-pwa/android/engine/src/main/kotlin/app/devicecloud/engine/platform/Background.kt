package app.devicecloud.engine.platform

import java.time.Duration
import kotlinx.coroutines.flow.StateFlow

enum class RunRequestReason { Schedule, RunRequested, UserInitiated, Continuation }

/** @property jobId null when the run must pick the due Jobs itself. */
data class RunRequest(
    val jobId: String?,
    val reason: RunRequestReason,
    val requiresUnmeteredNetwork: Boolean = false,
    val requiresCharging: Boolean = false,
    val initialDelay: Duration = Duration.ZERO,
)

/** Scheduling in the background (§7). */
interface BackgroundScheduler {
    /** Unique periodic tick. */
    fun ensurePeriodicTick(intervalMinutes: Int)

    /** Unique work per Device, with the constraints of the request. */
    fun enqueueRun(request: RunRequest)

    /** UIDT (API 34+) or foreground service started from the visible app. */
    fun enqueueUserInitiatedRun(request: RunRequest)
}

/** End of the slice, on the [EngineClock.elapsedRealtime] scale. */
data class Deadline(val atElapsedRealtime: Duration)

enum class StopReason { SystemStopped, ForegroundTimeout, UserStopped, Unlinked }

/** `onStopped`, `onTimeout`, «Detener» and `unlink` (§7.5). Once set, the reason does not go back to null. */
fun interface StopSignal {
    fun requested(): StateFlow<StopReason?>
}

data class RunProgress(
    val jobId: String,
    val phase: RunPhase,
    val filesDone: Long,
    val filesTotal: Long?,
    val bytesDone: Long,
    val bytesTotal: Long?,
)

/** What the system gives to a slice in progress. */
interface ExecutionContext {
    val deadline: Deadline?
    val stopSignal: StopSignal

    /** False when the system does not allow it. */
    suspend fun promoteToForeground(progress: RunProgress): Boolean

    suspend fun reportProgress(progress: RunProgress)
}
