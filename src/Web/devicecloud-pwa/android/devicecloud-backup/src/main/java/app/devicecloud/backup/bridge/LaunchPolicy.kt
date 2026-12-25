package app.devicecloud.backup.bridge

import android.content.Intent

/** When a new shell Activity must close itself instead of loading the app a second time. */
object LaunchPolicy {
    /** The launcher Intent on top of a task that already has the app, not at its root. */
    fun isDuplicate(isTaskRoot: Boolean, intent: Intent): Boolean =
        !isTaskRoot && intent.action == Intent.ACTION_MAIN && intent.hasCategory(Intent.CATEGORY_LAUNCHER)
}
