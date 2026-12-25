package app.devicecloud.backup.bridge

import com.getcapacitor.Plugin
import com.getcapacitor.PluginCall
import com.getcapacitor.annotation.CapacitorPlugin

/** Replaces Capacitor's `WebView` plugin so the app's origin is always served from the APK (§3.5). */
@CapacitorPlugin(name = "LockedWebView")
class LockedWebViewPlugin : Plugin() {
    fun setServerAssetPath(call: PluginCall) = call.resolve()

    fun setServerBasePath(call: PluginCall) = call.resolve()

    fun getServerBasePath(call: PluginCall) = call.resolve()

    fun persistServerBasePath(call: PluginCall) = call.resolve()
}
