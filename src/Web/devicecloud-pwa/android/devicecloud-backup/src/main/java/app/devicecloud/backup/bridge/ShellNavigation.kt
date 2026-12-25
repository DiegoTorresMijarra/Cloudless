package app.devicecloud.backup.bridge

import android.content.Intent
import app.devicecloud.backup.platform.ShellRoute
import com.getcapacitor.JSObject

/**
 * The `navigate` event of a notification (app-android.md §3.5). The extras are of an exported activity, so anything may
 * have written them: only a known route and identifiers with the shape of one get through.
 */
fun navigateEvent(intent: Intent?): JSObject? {
    // An intent replayed from the recent apps was already answered by a process that is gone.
    if (intent == null || intent.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0) return null
    // Extras of a class the app does not have make reading them throw.
    return runCatching { read(intent) }.getOrNull()
}

private val ROUTES = setOf(
    ShellRoute.DEVICE_STATUS,
    ShellRoute.JOB_RUNS,
    ShellRoute.PENDING_DELETIONS,
    ShellRoute.RELINK,
    ShellRoute.UPDATE,
)

private fun read(intent: Intent): JSObject? {
    val route = intent.getStringExtra(ShellRoute.EXTRA_ROUTE)?.takeIf { it in ROUTES } ?: return null
    val params = JSObject()
    for (name in listOf(ShellRoute.EXTRA_JOB_ID, ShellRoute.EXTRA_RUN_ID)) {
        val value = intent.getStringExtra(name) ?: continue
        if (!ShellRoute.isId(value)) return null
        params.put(name, value)
    }
    intent.removeExtra(ShellRoute.EXTRA_ROUTE)
    return JSObject().put("route", route).put("params", params)
}
