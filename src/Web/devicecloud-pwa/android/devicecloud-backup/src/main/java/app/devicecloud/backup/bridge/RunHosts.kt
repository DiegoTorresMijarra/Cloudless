package app.devicecloud.backup.bridge

import app.devicecloud.engine.platform.StopSignal
import kotlinx.coroutines.selects.select
import kotlinx.coroutines.launch
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.delay
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.Job
import kotlin.time.Duration
import android.app.Notification
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.util.Log
import app.devicecloud.backup.platform.AndroidNotifier
import app.devicecloud.engine.platform.LeaseKind
import app.devicecloud.engine.platform.RunPhase
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StopReason
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.time.Instant

/** The one notification of the run, of a promoted work, of the service or of the job (§10). */
internal fun AgentGraph.runNotification(context: Context, progress: RunProgress?, jobName: String?): Notification {
    val stop = PendingIntent.getBroadcast(
        context,
        0,
        Intent(context, StopRunReceiver::class.java),
        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
    )
    return notifier.progressNotification(progress ?: RunProgress("", RunPhase.Scanning, 0, null, 0, null), jobName, stop)
}

internal fun AgentGraph.postRunNotification(context: Context, progress: RunProgress, jobName: String?) =
    context.getSystemService(NotificationManager::class.java)
        .notify(AndroidNotifier.PROGRESS_NOTIFICATION_ID, runNotification(context, progress, jobName))

/** The host of «copy now»: the service and the job are already in the foreground. */
internal class ForegroundHost(private val graph: AgentGraph, private val context: Context) : SliceHost {
    override suspend fun promote(progress: RunProgress, jobName: String?) = true

    override fun update(progress: RunProgress, jobName: String?) =
        graph.postRunNotification(context, progress, jobName)

    override fun withdraw() =
        context.getSystemService(NotificationManager::class.java).cancel(AndroidNotifier.PROGRESS_NOTIFICATION_ID)
}

/**
 * The run the user asked for (§7.3): without time limit. With the gate taken it only leaves the order to its owner.
 * What is left for later goes on as ordinary work.
 */
internal suspend fun AgentGraph.copyNow(
    jobId: String,
    context: Context,
    stop: StopController,
    orderedAt: Instant? = null,
) {
    try {
        var end = SliceEnd()
        runSlice(runGate, LeaseKind.UserInitiated, jobId, orderedAt) { permit ->
            end = sliceRunner().run(permit, ForegroundHost(this, context), stop, limit = null)
        }
        end.next?.let { withContext(Dispatchers.IO) { background.enqueueRun(it) } }
    } catch (e: CancellationException) {
        throw e
    } catch (e: Exception) {
        // Nobody is above a service to hear it.
        Log.w("CopyNow", "The run failed", e)
    } finally {
        runControl.close(stop)
    }
}

/**
 * Returns when this run ends, or [budget] after the user or the system took its foreground away: its notification
 * and its component do not wait for an engine that is slow to reach a safe point (§7.3). The run goes on.
 */
internal suspend fun Job.joinOrLetGo(stop: StopSignal, budget: Duration) = coroutineScope {
    val overdue = launch {
        stop.requested().first { it != null && it != StopReason.SystemStopped }
        delay(budget)
    }
    select {
        onJoin {}
        overdue.onJoin {}
    }
    overdue.cancel()
}

