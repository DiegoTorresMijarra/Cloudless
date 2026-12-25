package app.devicecloud.backup.bridge

import com.getcapacitor.Plugin
import com.getcapacitor.PluginCall
import com.getcapacitor.PluginMethod
import com.getcapacitor.annotation.CapacitorPlugin

/**
 * Takes the page's access to Capacitor's `SystemBars` plugin away (§3.5).
 *
 * The core plugin is still loaded before this one takes its name: the window insets listener it
 * installs on load, which keeps the page clear of the system bars, stays.
 */
@CapacitorPlugin(name = "SystemBars")
class LockedSystemBarsPlugin : Plugin() {
    @PluginMethod
    fun setStyle(call: PluginCall) = call.unimplemented()

    @PluginMethod
    fun show(call: PluginCall) = call.unimplemented()

    @PluginMethod
    fun hide(call: PluginCall) = call.unimplemented()

    @PluginMethod
    fun setAnimation(call: PluginCall) = call.unimplemented()
}
