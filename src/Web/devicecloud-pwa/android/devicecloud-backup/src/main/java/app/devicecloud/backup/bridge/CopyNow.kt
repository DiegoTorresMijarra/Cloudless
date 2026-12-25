package app.devicecloud.backup.bridge

import android.app.Service
import android.app.job.JobParameters
import android.app.job.JobService
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.IBinder

/** «Copiar ahora» on API 29 to 33, and when the user-initiated job cannot be scheduled (§7.3). */
class CopyNowService : Service() {
    override fun onBind(intent: Intent?): IBinder? = null
}

/** «Copiar ahora» as a user-initiated data transfer job, API 34+. */
class CopyNowJobService : JobService() {
    override fun onStartJob(params: JobParameters): Boolean = false

    override fun onStopJob(params: JobParameters): Boolean = false
}

/** «Detener» of the notification of the run. */
class StopRunReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) = Unit
}
