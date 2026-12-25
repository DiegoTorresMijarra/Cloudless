package app.devicecloud.backup.bridge

import android.app.Activity
import android.app.AlertDialog
import android.app.Application
import android.content.DialogInterface
import android.os.Build
import android.os.Bundle
import kotlin.coroutines.resume
import kotlinx.coroutines.suspendCancellableCoroutine

private const val ACCEPT_DELAY_MILLIS = 1_000L

/** A native question the page cannot answer. False without a screen, when dismissed or when refused. */
internal suspend fun askNatively(
    activity: Activity?,
    title: Int,
    message: (Activity) -> String,
    accept: Int,
    cancel: Int,
): Boolean {
    if (activity == null) return false
    return suspendCancellableCoroutine { continuation ->
        activity.runOnUiThread {
            if (activity.isFinishing || activity.isDestroyed || !continuation.isActive) {
                if (continuation.isActive) continuation.resume(false)
                return@runOnUiThread
            }
            var accepted = false
            val dialog = AlertDialog.Builder(activity)
                .setTitle(title)
                .setMessage(message(activity))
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
