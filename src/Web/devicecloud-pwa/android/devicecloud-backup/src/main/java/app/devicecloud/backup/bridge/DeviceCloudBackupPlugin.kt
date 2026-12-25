package app.devicecloud.backup.bridge

import com.getcapacitor.Plugin
import com.getcapacitor.PluginCall
import com.getcapacitor.PluginMethod
import com.getcapacitor.annotation.CapacitorPlugin
import kotlinx.coroutines.CoroutineScope

/** What the plugin needs from the app; tests replace it. */
class ShellHost(
    val bridgeSupported: () -> Boolean,
    val configurator: ShellConfigurator,
    val appVersion: String,
    val versionCode: Long,
    val scope: CoroutineScope,
)

/** Bridge between the PWA and the engine (app-android.md §2.1). Methods arrive with later issues. */
@CapacitorPlugin(name = "DeviceCloudBackup")
class DeviceCloudBackupPlugin : Plugin() {
    var shell: ShellHost? = null

    @PluginMethod
    fun getShellConfig(call: PluginCall) = call.resolve()

    @PluginMethod
    fun configureServer(call: PluginCall) = call.resolve()
}
