package app.devicecloud.backup.bridge

import android.content.Context
import android.content.Intent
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
    fun batteryExemption(call: PluginCall) = Unit

    fun notificationPermission(call: PluginCall) = Unit

    fun notificationSettings(call: PluginCall) = Unit

    fun onScreenClosed() = Unit

    fun onNotificationsAnswered() = Unit

    fun dispose() = Unit
}
