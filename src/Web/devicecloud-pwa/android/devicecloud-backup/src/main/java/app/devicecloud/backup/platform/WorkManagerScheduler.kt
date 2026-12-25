package app.devicecloud.backup.platform

import android.net.NetworkCapabilities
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
import app.devicecloud.engine.platform.RunRequestReason
import app.devicecloud.engine.schedule.RunConditions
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
     * The next slice is appended behind the one in progress, so that `KEEP` cannot drop it. Any other run is kept,
     * and one still waiting takes the conditions of this request: they come from the Jobs that are due now, so none
     * of them waits for the conditions of an earlier one.
     */
    override fun enqueueRun(request: RunRequest) {
        val work = runRequest(request)
        if (request.reason == RunRequestReason.Continuation) {
            workManager.enqueueUniqueWork(RUN, ExistingWorkPolicy.APPEND_OR_REPLACE, work).result.get()
            return
        }
        workManager.enqueueUniqueWork(RUN, backingOff(), work).result.get()
        val wanted = constraints(request)
        workManager.getWorkInfosForUniqueWork(RUN).get()
            .filter { (it.state == WorkInfo.State.ENQUEUED || it.state == WorkInfo.State.BLOCKED) && it.constraints != wanted }
            .forEach { workManager.updateWork(runRequest(request, it.id)).get() }
    }

    /**
     * This request comes with a good answer of the server: a run that waits for the backoff of a failure starts
     * anew. One in progress is never replaced.
     */
    private fun backingOff(): ExistingWorkPolicy {
        val works = workManager.getWorkInfosForUniqueWork(RUN).get()
        val waiting = works.none { it.state == WorkInfo.State.RUNNING } &&
            works.any { it.state == WorkInfo.State.ENQUEUED && it.runAttemptCount > 0 }
        return if (waiting) ExistingWorkPolicy.REPLACE else ExistingWorkPolicy.KEEP
    }

    override fun enqueueUserInitiatedRun(request: RunRequest) =
        copyNow.start(requireNotNull(request.jobId) { "Copy now is of one Job" })

    /** What the run work [id] waited for; none when it is unknown. */
    fun conditionsOfRun(id: UUID): RunConditions {
        val constraints = workManager.getWorkInfoById(id).get()?.constraints ?: return RunConditions.NONE
        val unmetered = constraints.requiredNetworkRequest?.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED)
        return RunConditions(unmetered == true, constraints.requiresCharging())
    }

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

    private fun networkConstraint(unmeteredOnly: Boolean): Constraints.Builder {
        val type = if (unmeteredOnly) NetworkType.UNMETERED else NetworkType.CONNECTED
        return Constraints.Builder().setRequiredNetworkRequest(serverNetwork(unmeteredOnly), type)
    }

    companion object {
        const val TICK = "devicecloud-tick"
        const val RUN = "devicecloud-run"
        private const val BACKOFF_SECONDS = 30L
    }
}
