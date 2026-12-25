package app.devicecloud.backup.platform

import android.content.Intent

/**
 * What a notification opens: a route of the closed list of §3.5 with its ids, never a URL. An id that is not
 * a UUID is not carried. The shell activity is exported, so whoever reads the extras validates them again.
 */
data class ShellRoute(val name: String, val jobId: String? = null, val runId: String? = null) {
    /** Explicit; [identifier] keeps the pending intents of different notifications apart. */
    fun intent(packageName: String, identifier: String): Intent = Intent()
        .setClassName(packageName, SHELL_ACTIVITY)
        // Back to the shell already in the task, closing what is on top of it: never a second one.
        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
        .setIdentifier(identifier)
        .putExtra(EXTRA_ROUTE, name)
        .apply {
            jobId?.takeIf(UUID::matches)?.let { putExtra(EXTRA_JOB_ID, it) }
            runId?.takeIf(UUID::matches)?.let { putExtra(EXTRA_RUN_ID, it) }
        }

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

        private val UUID = Regex("[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}")

        fun isId(value: String?) = value != null && UUID.matches(value)
    }
}
