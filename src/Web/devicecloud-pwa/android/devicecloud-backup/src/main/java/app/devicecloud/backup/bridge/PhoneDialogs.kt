package app.devicecloud.backup.bridge

import android.annotation.SuppressLint
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.Settings
import com.getcapacitor.PluginCall
import java.util.concurrent.atomic.AtomicBoolean

/**
 * The system dialogs of battery and notifications (app-android.md §7.4 and §10). [open] is the flag of the one
 * dialog of the process. The calls resolve with no data when the dialog closes: the page reads the phone again.
 */
internal class PhoneDialogs(
    private val context: Context,
    private val open: AtomicBoolean,
    private val launchScreen: (PluginCall, Intent) -> Unit,
    private val requestNotifications: (PluginCall) -> Unit,
) {
    /** Set on the thread of the plugin and read on the main one, where Android answers. */
    @Volatile
    private var pending: PluginCall? = null

    /** The dialog of Android that takes this app out of battery optimization, only when the person asks (§7.4). */
    @SuppressLint("BatteryLife")
    fun batteryExemption(call: PluginCall) = show(call) {
        launchScreen(
            call,
            Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.fromParts("package", context.packageName, null)),
        )
    }

    /** Before Android 13 there is no permission to ask for. */
    fun notificationPermission(call: PluginCall) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) return call.resolve()
        show(call) { requestNotifications(call) }
    }

    fun notificationSettings(call: PluginCall) = show(call) {
        launchScreen(
            call,
            Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName),
        )
    }

    /** The screen or the permission dialog closed, whatever the person chose. */
    fun onClosed() {
        take()?.resolve()
    }

    /** The screen is destroyed: its dialog no longer has a page to answer. */
    fun dispose() {
        take()?.reject("cancelled_by_user", "cancelled_by_user")
    }

    private fun show(call: PluginCall, launch: () -> Unit) {
        if (!open.compareAndSet(false, true)) throw BridgeError("cancelled_by_user")
        pending = call
        try {
            launch()
        } catch (error: RuntimeException) {
            take()
            throw BridgeError(null)
        }
    }

    private fun take(): PluginCall? {
        val call = pending ?: return null
        pending = null
        open.set(false)
        return call
    }
}
