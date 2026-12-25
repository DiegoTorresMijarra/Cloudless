package app.devicecloud.backup.platform

import android.net.NetworkCapabilities
import android.net.NetworkRequest
import androidx.work.BackoffPolicy
import androidx.work.Constraints
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.ListenableWorker
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequest
import androidx.work.PeriodicWorkRequest
import androidx.work.WorkInfo
import androidx.work.WorkManager
import app.devicecloud.engine.platform.BackgroundScheduler
import app.devicecloud.engine.platform.RunRequest
import java.util.UUID
import java.util.concurrent.TimeUnit

/**
 * The works of app-android.md §7: one periodic `devicecloud-tick` and one `devicecloud-run` for the Device. It
 * blocks until WorkManager has written a run, so it is called off the main thread for that.
 */
class WorkManagerScheduler(
    private val workManager: WorkManager,
    private val tickWorker: Class<out ListenableWorker>,
    private val runWorker: Class<out ListenableWorker>,
    private val copyNow: CopyNowStarter,
) : BackgroundScheduler {
    /** Also brings back a tick that was cancelled (a forced stop). */
    override fun ensurePeriodicTick(intervalMinutes: Int) {
        workManager.enqueueUniquePeriodicWork(TICK, ExistingPeriodicWorkPolicy.KEEP, tickRequest(intervalMinutes))
    }

    /**
     * `KEEP`, and a run still waiting takes the conditions of this request: they come from all the Jobs that are due
     * now, so none of them waits for the conditions of an earlier one.
     */
    override fun enqueueRun(request: RunRequest) {
        val work = runRequest(request)
        workManager.enqueueUniqueWork(RUN, ExistingWorkPolicy.KEEP, work).result.get()
        val wanted = constraints(request)
        workManager.getWorkInfosForUniqueWork(RUN).get()
            .filter { (it.state == WorkInfo.State.ENQUEUED || it.state == WorkInfo.State.BLOCKED) && it.constraints != wanted }
            .forEach { workManager.updateWork(runRequest(request, it.id)).get() }
    }

    /** Until 0242 brings the user-initiated job, the ordinary run without conditions. */
    override fun enqueueUserInitiatedRun(request: RunRequest) =
        enqueueRun(request.copy(requiresUnmeteredNetwork = false, requiresCharging = false))

    internal fun tickRequest(intervalMinutes: Int): PeriodicWorkRequest =
        PeriodicWorkRequest.Builder(tickWorker, intervalMinutes.toLong(), TimeUnit.MINUTES)
            .setConstraints(networkConstraint(unmeteredOnly = false).build())
            .setBackoffCriteria(BackoffPolicy.EXPONENTIAL, BACKOFF_SECONDS, TimeUnit.SECONDS)
            .build()

    internal fun runRequest(request: RunRequest, id: UUID? = null): OneTimeWorkRequest =
        OneTimeWorkRequest.Builder(runWorker)
            .setConstraints(constraints(request))
            .setBackoffCriteria(BackoffPolicy.EXPONENTIAL, BACKOFF_SECONDS, TimeUnit.SECONDS)
            .setInitialDelay(request.initialDelay.toMillis(), TimeUnit.MILLISECONDS)
            .apply { if (id != null) setId(id) }
            .build()

    private fun constraints(request: RunRequest): Constraints =
        networkConstraint(request.requiresUnmeteredNetwork).setRequiresCharging(request.requiresCharging).build()

    /**
     * The only place that says what network a work waits for (§7.2). The server is at home: a Wi-Fi without
     * internet, or a VPN, serves, so neither `INTERNET`, `VALIDATED` nor `NOT_VPN` is asked for. The type is
     * only for the APIs where WorkManager takes no request (below 28).
     */
    private fun networkConstraint(unmeteredOnly: Boolean): Constraints.Builder {
        val request = NetworkRequest.Builder().removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
        if (unmeteredOnly) request.addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED)
        val type = if (unmeteredOnly) NetworkType.UNMETERED else NetworkType.CONNECTED
        return Constraints.Builder().setRequiredNetworkRequest(request.build(), type)
    }

    companion object {
        const val TICK = "devicecloud-tick"
        const val RUN = "devicecloud-run"
        private const val BACKOFF_SECONDS = 30L
    }
}
