package app.devicecloud.backup.platform

import android.app.Service
import android.app.job.JobService
import android.content.Context

/** Starts «copy now» the way each API allows (§7.3). */
class CopyNowStarter(
    private val context: Context,
    private val jobService: Class<out JobService>,
    private val foregroundService: Class<out Service>,
) {
    fun start(jobId: String) = Unit

    companion object {
        const val EXTRA_JOB_ID = "jobId"
    }
}
