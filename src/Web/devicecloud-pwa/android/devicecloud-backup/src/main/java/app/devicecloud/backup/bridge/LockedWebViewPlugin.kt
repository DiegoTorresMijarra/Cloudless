package app.devicecloud.backup.bridge

import com.getcapacitor.Plugin
import com.getcapacitor.PluginCall
import com.getcapacitor.PluginMethod
import com.getcapacitor.annotation.CapacitorPlugin

/** Replaces Capacitor's `WebView` plugin so the app's origin is always served from the APK (§3.5). */
@CapacitorPlugin(name = "WebView")
class LockedWebViewPlugin : Plugin() {
    @PluginMethod
    fun setServerAssetPath(call: PluginCall) = call.unimplemented()

    @PluginMethod
    fun setServerBasePath(call: PluginCall) = call.unimplemented()

    @PluginMethod
    fun getServerBasePath(call: PluginCall) = call.unimplemented()

    @PluginMethod
    fun persistServerBasePath(call: PluginCall) = call.unimplemented()
}
