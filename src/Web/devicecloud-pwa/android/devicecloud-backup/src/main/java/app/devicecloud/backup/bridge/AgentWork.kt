package app.devicecloud.backup.bridge

import android.content.Context
import androidx.work.CoroutineWorker
import androidx.work.ListenableWorker
import androidx.work.WorkerParameters
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.http.AgentIdentity
import app.devicecloud.engine.http.ServerAddresses
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.BackgroundScheduler
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.protocol.HttpBackupProtocolClient
import app.devicecloud.engine.schedule.Scheduler
import app.devicecloud.engine.schedule.TickResult
import app.devicecloud.engine.session.DeviceSession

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
    private var session: Pair<List<String>, DeviceSession>? = null

    suspend fun tick(): TickResult = scheduler()?.tick() ?: TickResult.Done

    suspend fun refresh(): TickResult = scheduler()?.refresh() ?: TickResult.Done

    private suspend fun scheduler(): Scheduler? {
        val session = session() ?: return null
        val client = HttpBackupProtocolClient(session.channel)
        return Scheduler(store, clock, client::getJobs, { session.status().state }, background(), environment.appVersion)
    }

    /** One session for as long as the addresses of the server stay. */
    @Synchronized
    private fun sessionFor(urls: List<String>): DeviceSession? {
        session?.let { (known, kept) -> if (known == urls) return kept }
        val servers = try {
            ServerAddresses(urls.first(), urls.getOrNull(1), allowLoopbackHttp)
        } catch (_: IllegalArgumentException) {
            return null
        }
        val agent = AgentIdentity(environment.appVersion, environment.abi)
        return DeviceSession(servers, agent, vault, store, clock).also { session = urls to it }
    }

    private suspend fun session(): DeviceSession? {
        try {
            vault.load() ?: return null
        } catch (_: CredentialUnreadable) {
            return null
        }
        val urls = serverUrls()
        return if (urls.isEmpty()) null else sessionFor(urls)
    }
}

internal fun TickResult.toWorkResult(): ListenableWorker.Result = when (this) {
    TickResult.Done -> ListenableWorker.Result.success()
    TickResult.Retry -> ListenableWorker.Result.retry()
}

/** What `devicecloud-run` does with the lease (app-android.md §7.6). */
internal suspend fun runSlice(gate: RunGate, slice: suspend (RunPermit) -> Unit): ListenableWorker.Result {
    // Someone else is running: a success, so that nothing is retried.
    val permit = gate.tryAcquire(LeaseKind.Worker) ?: return ListenableWorker.Result.success()
    try {
        slice(permit)
    } finally {
        gate.release(permit)
    }
    return ListenableWorker.Result.success()
}

/** `devicecloud-tick` (§7.1). */
class TickWorker(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = AgentGraph.of(applicationContext).jobs.tick().toWorkResult()
}

/** `devicecloud-run`: its slices arrive with 0242. */
class RunWorker(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result = runSlice(AgentGraph.of(applicationContext).runGate) {}
}
