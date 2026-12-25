package app.devicecloud.engine.run

import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.LocalRun
import app.devicecloud.engine.platform.SourceReader
import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.protocol.BackupProtocolClient
import app.devicecloud.engine.protocol.v1.AgentJob
import app.devicecloud.engine.protocol.v1.AgentJobSource
import app.devicecloud.engine.protocol.v1.ProtocolLimits
import app.devicecloud.engine.protocol.v1.RunTrigger
import app.devicecloud.engine.scan.DeletionDetector
import app.devicecloud.engine.scan.ScanSettings
import app.devicecloud.engine.scan.SourceScanner
import app.devicecloud.engine.schedule.Scheduler
import java.io.IOException
import java.util.UUID
import kotlin.time.Duration
import kotlinx.coroutines.delay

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

/**
 * The part of a run that goes from opening it to closing its plan (app-android.md §6). Each step is saved before
 * the server is told, so that another slice goes on from there.
 */
class PlanCoordinator(
    private val protocol: BackupProtocolClient,
    private val gate: RunGate,
    private val scanner: SourceScanner,
    private val detector: DeletionDetector,
    private val scheduler: Scheduler,
    private val clock: EngineClock,
    private val stop: StopSignal,
    private val readers: (AgentJobSource) -> SourceReader,
    private val settings: ScanSettings = ScanSettings(),
    private val newId: () -> String = { UUID.randomUUID().toString() },
    private val pause: suspend (Duration) -> Unit = { delay(it) },
) {
    suspend fun run(job: AgentJob, trigger: RunTrigger, limits: ProtocolLimits, permit: RunPermit): PlanOutcome =
        PlanOutcome.Stopped
}
