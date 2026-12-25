package app.devicecloud.backup.platform

import android.content.Intent

/** What a notification opens: a route of the closed list of §3.5 with validated ids, never a URL. */
data class ShellRoute(val name: String, val jobId: String? = null, val runId: String? = null) {
    fun intent(packageName: String): Intent = Intent()

    companion object {
        const val SHELL_ACTIVITY = "app.devicecloud.android.MainActivity"
        const val EXTRA_ROUTE = "route"
        const val EXTRA_JOB_ID = "jobId"
        const val EXTRA_RUN_ID = "runId"

        const val DEVICE_STATUS = "device-status"
        const val JOB_RUNS = "job-runs"
        const val PENDING_DELETIONS = "pending-deletions"
        const val RELINK = "relink"
        const val UPDATE = "update"
    }
}
