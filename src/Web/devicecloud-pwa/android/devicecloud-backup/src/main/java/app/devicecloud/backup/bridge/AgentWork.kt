package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.StopController
import kotlinx.coroutines.async
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.CancellationException
import android.app.NotificationManager
import android.content.Context
import android.content.pm.ServiceInfo
import android.os.Build
import android.util.Log
import androidx.work.CoroutineWorker
import androidx.work.ForegroundInfo
import androidx.work.ListenableWorker
import androidx.work.WorkerParameters
import app.devicecloud.backup.platform.AndroidNotifier
import app.devicecloud.engine.gate.RunGate
import app.devicecloud.engine.gate.RunPermit
import app.devicecloud.engine.http.HttpChannel
import app.devicecloud.engine.platform.AppEnvironment
import app.devicecloud.engine.platform.BackgroundScheduler
import app.devicecloud.engine.platform.CredentialStore
import app.devicecloud.engine.platform.CredentialUnreadable
import app.devicecloud.engine.platform.DeviceConditions
import app.devicecloud.engine.platform.EngineClock
import app.devicecloud.engine.platform.EngineStateStore
import app.devicecloud.backup.platform.SafPermissions
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.StopReason
import app.devicecloud.engine.protocol.BackupProtocolClient
import app.devicecloud.engine.protocol.HttpBackupProtocolClient
import app.devicecloud.engine.schedule.RunConditions
import app.devicecloud.engine.schedule.Scheduler
import app.devicecloud.engine.schedule.TickResult
import app.devicecloud.engine.session.DeviceSession
import java.time.Duration
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONException
import org.json.JSONObject
import java.time.Instant

/** The linked server as the engine asks it. */
internal class ServerLink(val channel: HttpChannel, val client: BackupProtocolClient, val scheduler: Scheduler)

/** How long the permission of a choice of the picker is kept while no Job has it. */
private val UNSAVED_CHOICE: Duration = Duration.ofHours(24)

/** The scheduler of the linked Device; without a link there is nothing to ask. */
internal class JobTicks(
    private val vault: CredentialStore,
    private val store: EngineStateStore,
    private val clock: EngineClock,
    private val environment: AppEnvironment,
    private val sessions: suspend () -> DeviceSession?,
    private val background: () -> BackgroundScheduler,
    private val device: DeviceConditions? = null,
    /** After a pass of the scheduler, however it went. */
    private val onPass: suspend () -> Unit = {},
) {
    suspend fun tick(): TickResult = pass { it.tick() }

    suspend fun refresh(): TickResult = pass { it.refresh() }

    /** [refresh] for the app: what the answer makes useless is let go. */
    suspend fun refreshAndTidy(permissions: SafPermissions): TickResult = pass {
        it.refresh { inUse -> permissions.releaseUnused(inUse, clock.wallNow() - UNSAVED_CHOICE) }
    }

    private suspend fun pass(run: suspend (Scheduler) -> TickResult): TickResult = try {
        scheduler()?.let { run(it) } ?: TickResult.Done
    } finally {
        onPass()
    }

    /** The one of the linked Device, with its session. */
    suspend fun channel(): HttpChannel? = session()?.channel

    /** From the copy at hand. One that is not due runs because it was asked for by hand: it has no conditions. */
    internal suspend fun jobInfo(jobId: String): JobInfo? {
        scheduler()?.due()?.firstOrNull { it.job.id == jobId }?.let { return JobInfo(it.job.name, it.conditions) }
        val copy = store.transaction { jobs().firstOrNull { it.jobId == jobId } } ?: return null
        val name = try {
            JSONObject(copy.json).optString("name")
        } catch (_: JSONException) {
            return null
        }
        return JobInfo(name, RunConditions.NONE)
    }

    /** What a slice talks to the server with; null without a link. */
    suspend fun link(): ServerLink? {
        val session = session() ?: return null
        val client = HttpBackupProtocolClient(session.channel)
        val scheduler =
            Scheduler(store, clock, client::getJobs, { session.status().state }, background(), environment.appVersion, device)
        return ServerLink(session.channel, client, scheduler)
    }

    private suspend fun scheduler(): Scheduler? = link()?.scheduler

    private suspend fun session(): DeviceSession? {
        try {
            vault.load() ?: return null
        } catch (_: CredentialUnreadable) {
            return null
        }
        return sessions()
    }
}

/**
 * A retry of WorkManager also holds back the periodic tick, up to five hours: after a few attempts the work ends,
 * and the next tick asks again (§7.1).
 */
internal fun workResult(retry: Boolean, attempt: Int): ListenableWorker.Result =
    if (retry && attempt < SliceLimits.RetryAttempts) ListenableWorker.Result.retry() else ListenableWorker.Result.success()

/** What a run does with the lease (app-android.md §7.6). */
internal suspend fun runSlice(
    gate: RunGate,
    kind: LeaseKind = LeaseKind.Worker,
    userJobId: String? = null,
    orderedAt: Instant? = null,
    slice: suspend (RunPermit) -> Unit,
): ListenableWorker.Result {
    // Someone else is running: a success, so that nothing is retried.
    val permit = gate.tryAcquire(kind, userJobId, orderedAt) ?: return ListenableWorker.Result.success()
    try {
        slice(permit)
    } finally {
        gate.release(permit)
    }
    return ListenableWorker.Result.success()
}

/** `devicecloud-tick` (§7.1). */
class TickWorker(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result {
        val graph = AgentGraph.of(applicationContext)
        val result = workResult(graph.jobs.tick() == TickResult.Retry, runAttemptCount)
        // Its own interval, and after the backup: what fails here does not retry the tick (§11).
        graph.updates.checkInBackground(::logUpdateFailure)
        return result
    }
}

/** `devicecloud-run` (§7.3): one slice, and the next one appended when there is work left. */
class RunWorker(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result {
        val graph = AgentGraph.of(applicationContext)
        val stop = graph.runControl.open()
        // Apart from the work, which may end before an engine that is slow to stop.
        val run = graph.processScope.async { slice(graph, stop) }
        try {
            run.joinOrLetGo(stop, graph.stopBudget)
        } catch (e: CancellationException) {
            run.cancel()
            withContext(NonCancellable) { run.join() }
            throw e
        }
        return workResult(run.isCompleted && run.await().retry, runAttemptCount)
    }

    private suspend fun slice(graph: AgentGraph, stop: StopController): SliceEnd {
        var end = SliceEnd()
        try {
            runSlice(graph.runGate) { permit ->
                val conditions = withContext(Dispatchers.IO) { graph.background.conditionsOfRun(id) }
                end = graph.sliceRunner()
                    .run(permit, WorkHost(graph), stop, SliceLimits.SliceMaxDuration, conditions, ::cancelReason)
            }
        } finally {
            graph.runControl.close(stop)
        }
        end.next?.let { withContext(Dispatchers.IO) { graph.background.enqueueRun(it) } }
        return end
    }

    private fun cancelReason(): StopReason =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) workStopReason(stopReason) else StopReason.SystemStopped

    private inner class WorkHost(private val graph: AgentGraph) : SliceHost {
        /** Only an exempt or visible app may start a foreground service from here (Android 12+). */
        override suspend fun promote(progress: RunProgress, jobName: String?): Boolean {
            if (graph.appVisible()) {
                graph.store.forgetForegroundTimeout()
            } else if (!graph.conditions.batteryOptimizationExempt() || graph.store.foregroundQuotaSpent(graph.clock)) {
                return false
            }
            val notification = graph.runNotification(applicationContext, progress, jobName)
            return try {
                setForeground(
                    ForegroundInfo(
                        AndroidNotifier.PROGRESS_NOTIFICATION_ID,
                        notification,
                        ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC,
                    ),
                )
                true
            } catch (e: IllegalStateException) {
                Log.w("RunWorker", "The foreground was refused", e)
                false
            }
        }

        override fun update(progress: RunProgress, jobName: String?) =
            graph.postRunNotification(applicationContext, progress, jobName)

        override fun withdraw() = applicationContext.getSystemService(NotificationManager::class.java)
            .cancel(AndroidNotifier.PROGRESS_NOTIFICATION_ID)
    }
}
