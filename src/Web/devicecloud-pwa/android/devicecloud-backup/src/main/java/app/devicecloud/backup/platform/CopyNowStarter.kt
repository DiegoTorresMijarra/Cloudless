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

/**
 * Starts «copy now» the way each API allows (§7.3): a user-initiated data transfer job from API 34, a foreground
 * service before and when the job cannot be scheduled. It is called with the app on screen.
 */
class CopyNowStarter(
    private val context: Context,
    private val jobService: Class<out JobService>,
    private val foregroundService: Class<out Service>,
) {
    fun start(jobId: String) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE && scheduled(jobId)) return
        context.startForegroundService(Intent(context, foregroundService).putExtra(EXTRA_JOB_ID, jobId))
    }

    @RequiresApi(Build.VERSION_CODES.UPSIDE_DOWN_CAKE)
    private fun scheduled(jobId: String): Boolean = try {
        // WorkManager numbers its jobs from zero: this range stays clear of them.
        val job = JobInfo.Builder(FIRST_JOB_ID + (jobId.hashCode() and ID_MASK), ComponentName(context, jobService))
            .setUserInitiated(true)
            .setRequiredNetwork(serverNetwork(unmeteredOnly = false))
            .setExtras(PersistableBundle().apply { putString(EXTRA_JOB_ID, jobId) })
            .build()
        context.getSystemService(JobScheduler::class.java).schedule(job) == JobScheduler.RESULT_SUCCESS
    } catch (e: RuntimeException) {
        Log.w("CopyNow", "The user-initiated job was refused", e)
        false
    }

    companion object {
        const val EXTRA_JOB_ID = "jobId"
        private const val FIRST_JOB_ID = 0x0DC00000
        private const val ID_MASK = 0xFFFF
    }
}
