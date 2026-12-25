package app.devicecloud.backup.bridge

import android.content.Context
import androidx.work.CoroutineWorker
import androidx.work.ListenableWorker
import androidx.work.WorkerParameters
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.BackgroundScheduler
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.schedule.TickResult

/** The scheduler of the linked Device; without a link there is nothing to ask. */
internal class JobTicks(
    private val vault: CredentialStore,
    private val store: EngineStateStore,
    private val clock: EngineClock,
    private val environment: AppEnvironment,
    private val serverUrls: suspend () -> List<String>,
    private val background: () -> BackgroundScheduler,
    private val allowLoopbackHttp: Boolean,
) {
    suspend fun tick(): TickResult = TickResult.Done

    suspend fun refresh(): TickResult = TickResult.Done
}

internal fun TickResult.toWorkResult(): ListenableWorker.Result = ListenableWorker.Result.success()

/** What `devicecloud-run` does with the lease (app-android.md §7.6). */
internal suspend fun runSlice(gate: RunGate, slice: suspend (RunPermit) -> Unit): ListenableWorker.Result =
    ListenableWorker.Result.failure()

/** `devicecloud-tick` (§7.1). */
class TickWorker(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = Result.success()
}

/** `devicecloud-run`: its slices arrive with 0242. */
class RunWorker(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = Result.success()
}
