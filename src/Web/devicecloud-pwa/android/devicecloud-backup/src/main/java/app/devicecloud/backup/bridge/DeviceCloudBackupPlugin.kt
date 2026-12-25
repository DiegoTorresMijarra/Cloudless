package app.devicecloud.backup.bridge

import android.app.Activity
import android.content.Intent
import androidx.webkit.WebViewFeature
import com.getcapacitor.JSArray
import com.getcapacitor.JSObject
import com.getcapacitor.Plugin
import com.getcapacitor.PluginCall
import com.getcapacitor.PluginMethod
import com.getcapacitor.annotation.CapacitorPlugin
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

/** What the plugin needs from the app; tests replace it. */
class ShellHost(
    val bridgeSupported: () -> Boolean,
    val configurator: ShellConfigurator,
    val appVersion: String,
    val versionCode: Long,
    val scope: CoroutineScope,
    val allowLoopbackHttp: Boolean = false,
    val launchSignIn: (PluginCall, Intent) -> Unit = { _, _ -> },
)

/** Bridge between the PWA and the engine (app-android.md §2.1). Methods arrive with later issues. */
@CapacitorPlugin(name = "DeviceCloudBackup")
class DeviceCloudBackupPlugin : Plugin() {
    var shell: ShellHost? = null

    @PluginMethod
    fun getShellConfig(call: PluginCall) = answer(call) { host ->
        val urls = host.configurator.serverUrls()
        JSObject()
            .put("configured", urls.isNotEmpty())
            .put("serverUrls", JSArray(urls))
            .put("appVersion", host.appVersion)
            .put("versionCode", host.versionCode.toInt())
    }

    @PluginMethod
    fun configureServer(call: PluginCall) = answer(call) { host ->
        host.configurator.configure(call.getString("url"), call.getString("altUrl"))
        JSObject()
    }

    @PluginMethod
    fun openAuthorization(call: PluginCall) {
        call.resolve()
    }

    internal fun onSignInResult(resultCode: Int, data: Intent?) = Unit

    override fun handleOnDestroy() {
        shell?.scope?.cancel()
        shell = null
    }

    /** Without `WEB_MESSAGE_LISTENER` the bridge would fall back to an interface open to any frame (§3.5). */
    private fun answer(call: PluginCall, action: suspend (ShellHost) -> JSObject) {
        val host = shell ?: createHost().also { shell = it }
        if (!host.bridgeSupported()) {
            call.reject("bridge_unsupported", "bridge_unsupported")
            return
        }
        host.scope.launch {
            try {
                call.resolve(action(host))
            } catch (error: BridgeError) {
                call.reject(error.code, error.code)
            } catch (error: Exception) {
                call.reject("Unexpected error: ${error.javaClass.simpleName}")
            }
        }
    }

    private fun createHost(): ShellHost {
        val application = context.applicationContext
        val info = application.packageManager.getPackageInfo(application.packageName, 0)
        return ShellHost(
            { WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER) },
            AgentGraph.of(application).configurator(NativeServerConfirmation { context as? Activity }),
            info.versionName.orEmpty(),
            info.longVersionCode,
            CoroutineScope(SupervisorJob() + Dispatchers.Default),
        )
    }
}
