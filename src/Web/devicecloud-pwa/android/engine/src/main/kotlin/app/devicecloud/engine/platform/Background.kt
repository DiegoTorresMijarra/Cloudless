package app.devicecloud.engine.platform

import java.time.Duration
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch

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

/** The side that raises the signal. The first reason stays. */
class StopController : StopSignal {
    private val reason = MutableStateFlow<StopReason?>(null)

    override fun requested(): StateFlow<StopReason?> = reason.asStateFlow()

    fun stop(why: StopReason = StopReason.SystemStopped) {
        reason.compareAndSet(null, why)
    }
}

internal val StopSignal.isStopped: Boolean get() = requested().value != null

/**
 * For code that blocks: runs [action] on the thread that raises the signal, at once if it already was.
 * Closing the answer forgets the action.
 */
internal fun StopSignal.onStop(action: () -> Unit): AutoCloseable {
    val waiting = CoroutineScope(Dispatchers.Unconfined).launch {
        requested().first { it != null }
        action()
    }
    return AutoCloseable { waiting.cancel() }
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
