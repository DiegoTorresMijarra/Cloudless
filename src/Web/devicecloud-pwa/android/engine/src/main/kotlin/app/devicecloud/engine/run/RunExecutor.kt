package app.devicecloud.engine.run

import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.protocol.BackupProtocolClient
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.protocol.v1.RunReport
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.scan.DeletionDetector
import app.devicecloud.engine.scan.ScanSettings
import app.devicecloud.engine.scan.SourceScanner
import app.devicecloud.engine.schedule.Scheduler
import app.devicecloud.engine.tus.BandwidthLimiter
import app.devicecloud.engine.tus.UploadOutcome
import app.devicecloud.engine.tus.UploadRequest
import app.devicecloud.engine.tus.UploadSource
import java.io.IOException
import java.util.UUID
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlinx.coroutines.delay

/** One file through tus; `TusUploader::upload` is the real one. */
fun interface FileUploader {
    fun upload(request: UploadRequest, source: UploadSource, stop: StopSignal, onLocation: (String) -> Unit): UploadOutcome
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
    readers: (AgentJobSource) -> SourceReader,
    private val conditions: DeviceConditions,
    private val files: FileUploader,
    private val limiter: BandwidthLimiter = BandwidthLimiter(),
    settings: ScanSettings = ScanSettings(),
    newId: () -> String = { UUID.randomUUID().toString() },
    pause: suspend (Duration) -> Unit = { delay(it) },
    private val recheck: suspend () -> Unit = { delay(CONDITION_RECHECK) },
) {
    suspend fun run(job: AgentJob, trigger: RunTrigger, limits: ProtocolLimits, permit: RunPermit): RunOutcome =
        RunOutcome.Stopped

    companion object {
        val CONDITION_RECHECK = 60.seconds
        const val MAX_PARALLEL_UPLOADS = 2
    }
}
