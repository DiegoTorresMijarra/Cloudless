package app.devicecloud.backup.bridge

import android.app.NotificationManager
import android.app.Service
import android.app.job.JobParameters
import android.app.job.JobService
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager
import android.util.Log
import app.devicecloud.backup.platform.AndroidNotifier
import app.devicecloud.backup.platform.CopyNowStarter
import app.devicecloud.engine.platform.StopController
import app.devicecloud.engine.platform.StopReason
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import java.time.Instant

private const val WAKE_TAG = "devicecloud:copy-now"

/** The runs of «copy now» outlive the component that started them until they reach a safe point. */
internal val copies = CoroutineScope(SupervisorJob() + Dispatchers.Default + logged)

/** «Copiar ahora» on API 29 to 33, and when the user-initiated job cannot be scheduled (§7.3). */
class CopyNowService : Service() {
    private val main = Handler(Looper.getMainLooper())
    private val running = mutableSetOf<StopController>()
    private var lastStartId = 0
    private var foregroundRefused = false

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val graph = AgentGraph.of(this)
        lastStartId = startId
        try {
            startForeground(
                AndroidNotifier.PROGRESS_NOTIFICATION_ID,
                graph.runNotification(this, null, null),
                ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC,
            )
            foregroundRefused = false
        } catch (e: IllegalStateException) {
            foregroundRefused = true
            // The daily quota of `dataSync` is spent: the order is still noted and run while the process lives.
            Log.w("CopyNow", "The foreground was refused", e)
        }
        val jobId = intent?.getStringExtra(CopyNowStarter.EXTRA_JOB_ID)
        if (jobId == null) {
            finish()
            return START_NOT_STICKY
        }
        val stop = graph.runControl.open()
        running += stop
        // A foreground service does not keep the CPU awake by itself.
        val awake = getSystemService(PowerManager::class.java).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, WAKE_TAG)
        awake.setReferenceCounted(false)
        awake.acquire(SliceLimits.CopyNowWakeLockLimit.inWholeMilliseconds)
        copies.launch {
            val copy = launch { graph.copyNow(jobId, applicationContext, stop) }
            // Every way out of the copy, which may go on after the service has stopped.
            copy.invokeOnCompletion { if (awake.isHeld) awake.release() }
            copy.joinOrLetGo(stop, graph.stopBudget)
            main.post {
                running -= stop
                finish()
            }
        }
        return START_NOT_STICKY
    }

    /** API 35+: the service stops inside this call, and the engine ends out of the foreground (§7.3). */
    override fun onTimeout(startId: Int, fgsType: Int) {
        running.forEach { it.stop(StopReason.ForegroundTimeout) }
        val graph = AgentGraph.of(this)
        graph.processScope.launch { graph.store.foregroundTimedOut(graph.clock) }
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    override fun onDestroy() {
        running.forEach { it.stop(StopReason.SystemStopped) }
    }

    private fun finish() {
        if (running.isNotEmpty()) return
        stopForeground(STOP_FOREGROUND_REMOVE)
        // Without the foreground the progress is a plain notification, which nothing else takes away.
        if (foregroundRefused) {
            getSystemService(NotificationManager::class.java).cancel(AndroidNotifier.PROGRESS_NOTIFICATION_ID)
        }
        stopSelf(lastStartId)
    }
}

/** «Copiar ahora» as a user-initiated data transfer job, API 34+. */
class CopyNowJobService : JobService() {
    private val main = Handler(Looper.getMainLooper())
    private val running = mutableMapOf<Int, StopController>()

    override fun onStartJob(params: JobParameters): Boolean {
        val jobId = params.extras.getString(CopyNowStarter.EXTRA_JOB_ID) ?: return false
        val orderedAt = params.extras.getLong(CopyNowStarter.EXTRA_ORDERED_AT).takeIf { it > 0 }?.let(Instant::ofEpochMilli)
        val graph = AgentGraph.of(this)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            setNotification(
                params,
                AndroidNotifier.PROGRESS_NOTIFICATION_ID,
                graph.runNotification(this, null, null),
                JOB_END_NOTIFICATION_POLICY_REMOVE,
            )
        }
        val stop = graph.runControl.open()
        running[params.jobId] = stop
        graph.systemCopies[params.jobId] = stop
        copies.launch {
            val copy = launch { graph.copyNow(jobId, applicationContext, stop, orderedAt) }
            copy.joinOrLetGo(stop, graph.stopBudget)
            main.post {
                if (!running.remove(params.jobId, stop)) return@post
                graph.systemCopies -= params.jobId
                jobFinished(params, false)
            }
        }
        return true
    }

    override fun onStopJob(params: JobParameters): Boolean {
        val reason = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) params.stopReason else 0
        val why = jobStopReason(reason)
        val graph = AgentGraph.of(this)
        // Before the slice hears of it, so that it knows which orders came before the stop.
        if (why == StopReason.UserStopped) graph.stopByUser()
        running.remove(params.jobId)?.stop(why)
        graph.systemCopies -= params.jobId
        // What is left is enqueued as work by the run itself.
        return false
    }
}

/** «Detener» of the notification of the run. */
class StopRunReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        // Null when nobody broadcast it.
        val pending: PendingResult? = goAsync()
        AgentGraph.of(context).stopByUser().invokeOnCompletion { pending?.finish() }
    }
}
