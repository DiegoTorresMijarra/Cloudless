package app.devicecloud.backup.platform

import android.app.Service
import android.app.job.JobInfo
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.PersistableBundle
import android.util.Log
import androidx.annotation.RequiresApi
import java.time.Instant

/**
 * Starts «copy now» the way each API allows (§7.3): a user-initiated data transfer job from API 34, a foreground
 * service before and when the job cannot be scheduled. It is called with the app on screen.
 */
class CopyNowStarter(
    private val context: Context,
    private val jobService: Class<out JobService>,
    private val foregroundService: Class<out Service>,
    /** The jobs asked to stop: the system still lists them, and they take no more orders. */
    private val stopping: () -> Set<Int> = { emptySet() },
    private val now: () -> Instant = Instant::now,
) {
    fun start(jobId: String) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE && scheduled(jobId)) return
        context.startForegroundService(Intent(context, foregroundService).putExtra(EXTRA_JOB_ID, jobId))
    }

    @RequiresApi(Build.VERSION_CODES.UPSIDE_DOWN_CAKE)
    private fun scheduled(jobId: String): Boolean = try {
        val scheduler = context.getSystemService(JobScheduler::class.java)
        val pending = scheduler.allPendingJobs
        val stopped = stopping()
        // Scheduling it again would kill the copy in progress: the one there is does it.
        pending.any {
            it.service.className == jobService.name && it.extras.getString(EXTRA_JOB_ID) == jobId && it.id !in stopped
        } ||
            scheduler.schedule(userInitiated(jobId, freeId(pending))) == JobScheduler.RESULT_SUCCESS
    } catch (e: RuntimeException) {
        Log.w("CopyNow", "The user-initiated job was refused", e)
        false
    }

    /** Takes back the copies the system has not started yet; the ones in [started] stop by their own signal. */
    fun cancelWaiting(started: Set<Int>) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.UPSIDE_DOWN_CAKE) return
        val scheduler = context.getSystemService(JobScheduler::class.java)
        scheduler.allPendingJobs
            .filter { it.service.className == jobService.name && it.id !in started }
            .forEach { scheduler.cancel(it.id) }
    }

    /** WorkManager numbers its jobs from zero: this range stays clear of them. */
    private fun freeId(pending: List<JobInfo>): Int {
        val taken = pending.mapTo(mutableSetOf()) { it.id }
        return generateSequence(FIRST_JOB_ID) { it + 1 }.first { it !in taken }
    }

    @RequiresApi(Build.VERSION_CODES.UPSIDE_DOWN_CAKE)
    private fun userInitiated(jobId: String, id: Int) = JobInfo.Builder(id, ComponentName(context, jobService))
        .setUserInitiated(true)
        .setRequiredNetwork(serverNetwork(unmeteredOnly = false))
        .setExtras(
            PersistableBundle().apply {
                putString(EXTRA_JOB_ID, jobId)
                putLong(EXTRA_ORDERED_AT, now().toEpochMilli())
            },
        )
        .build()

    companion object {
        const val EXTRA_JOB_ID = "jobId"
        /** When the user asked for the copy, in milliseconds since the epoch: a job the system starts again keeps it. */
        const val EXTRA_ORDERED_AT = "orderedAt"
        private const val FIRST_JOB_ID = 0x0DC00000
    }
}
