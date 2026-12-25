package app.devicecloud.engine.schedule

import app.devicecloud.engine.platform.BackgroundScheduler
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.RunKind
import app.devicecloud.engine.protocol.JobsResult
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.session.SessionState
import java.time.Instant
import kotlin.time.Duration

/** A Job whose run is due; [resume] is the unfinished run to continue. */
data class DueJob(
    val job: AgentJob,
    val trigger: RunTrigger,
    val kind: RunKind,
    val dueAt: Instant,
    val resume: LocalRun? = null,
)

enum class TickResult {
    Done,
    /** The server could not be reached: the work is retried with backoff (§13). */
    Retry,
}

/** When the Jobs of the Device run (app-android.md §7.1): asks for them and enqueues the work of the due ones. */
class Scheduler(
    private val store: EngineStateStore,
    private val clock: EngineClock,
    private val getJobs: (etag: String?) -> JobsResult,
    private val sessionState: suspend () -> SessionState,
    private val background: BackgroundScheduler,
    private val appVersion: String,
) {
    /** One pass of the periodic tick. */
    suspend fun tick(): TickResult = TickResult.Done

    /** The pass the app asks for (`refreshJobs`): it also asks a server that said the app is too old. */
    suspend fun refresh(): TickResult = TickResult.Done

    /** The due Jobs of the copy at hand, the earliest first. */
    suspend fun due(): List<DueJob> = emptyList()

    /** No run is opened until [retryAfter] has passed (`run_limit_exceeded`, `429`). */
    suspend fun defer(retryAfter: Duration?) {}

    /** The server accepted the run of the Job: its request to run is spent. */
    suspend fun runOpened(jobId: String) {}
}
