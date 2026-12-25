package app.devicecloud.backup.bridge

import android.app.Activity
import android.app.AlertDialog
import android.app.Application
import android.content.Context
import android.content.DialogInterface
import android.os.Build
import android.os.Bundle
import app.devicecloud.backup.R
import kotlin.coroutines.resume
import kotlinx.coroutines.suspendCancellableCoroutine

/** Native dialog that shows the hosts the app will talk to (app-android.md §3.4). */
class NativeServerConfirmation(private val activity: () -> Activity?) : ServerConfirmation {
    override suspend fun confirm(servers: List<ServerToConfirm>): Boolean {
        val activity = activity() ?: return false
        return askNatively(
            activity,
            R.string.server_confirmation_title,
            activity.getString(R.string.server_confirmation_message, lines(activity, servers)),
            R.string.server_confirmation_accept,
            R.string.server_confirmation_cancel,
        )
    }

    private fun lines(context: Context, servers: List<ServerToConfirm>): String =
        servers.withIndex().joinToString("\n") { (index, server) ->
            val line = if (index == 0) {
                if (server.responded) R.string.server_primary else R.string.server_primary_unchecked
            } else {
                if (server.responded) R.string.server_alternative else R.string.server_alternative_unchecked
            }
            context.getString(line, server.authority)
        }
}

/**
 * The native question of the bridge, which the page can neither answer nor cover. False when refused or closed, and when
 * the activity cannot show it or goes away.
 */
internal suspend fun askNatively(
    activity: Activity,
    title: Int,
    message: String,
    accept: Int,
    cancel: Int,
): Boolean = suspendCancellableCoroutine { continuation ->
    activity.runOnUiThread {
        if (activity.isFinishing || activity.isDestroyed || !continuation.isActive) {
            if (continuation.isActive) continuation.resume(false)
            return@runOnUiThread
        }
        var accepted = false
        val dialog = AlertDialog.Builder(activity)
            .setTitle(title)
            .setMessage(message)
            .setPositiveButton(accept) { _, _ -> accepted = true }
            .setNegativeButton(cancel, null)
            .create()
        // A destroyed Activity takes its dialog with it without dismissing it.
        val destruction = OnDestroyed(activity) { dialog.dismiss() }
        activity.application.registerActivityLifecycleCallbacks(destruction)
        dialog.setOnDismissListener {
            activity.application.unregisterActivityLifecycleCallbacks(destruction)
            if (continuation.isActive) continuation.resume(accepted)
        }
        continuation.invokeOnCancellation { activity.runOnUiThread { dialog.dismiss() } }
        dialog.show()
        protect(dialog)
    }
}

/**
 * Against another app drawing over the dialog, or a tap meant for what was on screen before it. After
 * `show`, which is when the window and its buttons exist.
 */
private fun protect(dialog: AlertDialog) {
    dialog.window?.let { window ->
        window.decorView.filterTouchesWhenObscured = true
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) window.setHideOverlayWindows(true)
    }
    val accept = dialog.getButton(DialogInterface.BUTTON_POSITIVE)
    accept.isEnabled = false
    accept.postDelayed({ accept.isEnabled = true }, ACCEPT_DELAY_MILLIS)
}

private class OnDestroyed(private val target: Activity, private val action: () -> Unit) :
    Application.ActivityLifecycleCallbacks {
    override fun onActivityDestroyed(activity: Activity) {
        if (activity === target) action()
    }

    override fun onActivityCreated(activity: Activity, savedInstanceState: Bundle?) = Unit

    override fun onActivityStarted(activity: Activity) = Unit

    override fun onActivityResumed(activity: Activity) = Unit

    override fun onActivityPaused(activity: Activity) = Unit

    override fun onActivityStopped(activity: Activity) = Unit

    override fun onActivitySaveInstanceState(activity: Activity, outState: Bundle) = Unit
}

private const val ACCEPT_DELAY_MILLIS = 1_000L
