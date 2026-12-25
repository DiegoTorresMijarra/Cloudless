package app.devicecloud.backup.platform

import androidx.work.ListenableWorker
import androidx.work.OneTimeWorkRequest
import androidx.work.PeriodicWorkRequest
import androidx.work.WorkManager
import app.devicecloud.engine.platform.BackgroundScheduler
import app.devicecloud.engine.platform.RunRequest
import java.util.concurrent.TimeUnit

class WorkManagerScheduler(
    private val workManager: WorkManager,
    private val tickWorker: Class<out ListenableWorker>,
    private val runWorker: Class<out ListenableWorker>,
) : BackgroundScheduler {
    override fun ensurePeriodicTick(intervalMinutes: Int) = Unit

    override fun enqueueRun(request: RunRequest) = Unit

    override fun enqueueUserInitiatedRun(request: RunRequest) = Unit

    internal fun tickRequest(intervalMinutes: Int): PeriodicWorkRequest =
        PeriodicWorkRequest.Builder(tickWorker, intervalMinutes.toLong(), TimeUnit.MINUTES).build()

    internal fun runRequest(request: RunRequest): OneTimeWorkRequest = OneTimeWorkRequest.Builder(runWorker).build()

    companion object {
        const val TICK = "devicecloud-tick"
        const val RUN = "devicecloud-run"
    }
}
