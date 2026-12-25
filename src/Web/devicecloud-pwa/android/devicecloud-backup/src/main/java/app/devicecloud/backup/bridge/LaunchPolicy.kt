package app.devicecloud.backup.bridge

import android.content.Intent

/** When a new shell Activity must close itself instead of loading the app a second time. */
object LaunchPolicy {
    fun isDuplicate(isTaskRoot: Boolean, intent: Intent): Boolean = false
}
