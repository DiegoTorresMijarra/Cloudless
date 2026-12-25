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
import java.util.concurrent.atomic.AtomicReference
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
    val packageName: String = "app.devicecloud.android",
    val allowLoopbackHttp: Boolean = false,
    val launchSignIn: (PluginCall, Intent) -> Unit = { _, _ -> },
    val ensureTick: () -> Unit = {},
    val askForJobs: suspend () -> Unit = {},
    val linker: DeviceLinker? = null,
    val status: suspend () -> JSObject = { JSObject() },
    /** Outlives the activity: a link that waits for its answer has to end confirmed or rejected. */
    val linkScope: CoroutineScope = scope,
    val runControl: RunControl? = null,
)

/** «Ejecutar ahora» and «Detener» (app-android.md §7.1 and §7.5). */
interface RunControl {
    suspend fun runNow(jobId: String?)

    suspend fun stop()
}

private const val SIGN_IN_REQUEST = 0x0a17

/** Bridge between the PWA and the engine (app-android.md §2.1). Methods arrive with later issues. */
@CapacitorPlugin(name = "DeviceCloudBackup", requestCodes = [SIGN_IN_REQUEST])
class DeviceCloudBackupPlugin : Plugin() {
    var shell: ShellHost? = null
    private val signIn = AtomicReference<PluginCall?>()

    override fun load() {
        (shell ?: createHost().also { shell = it }).ensureTick()
    }

    @PluginMethod
    fun getShellConfig(call: PluginCall) = answer(call) { host ->
        val urls = host.configurator.serverUrls()
        JSObject()
            .put("configured", urls.isNotEmpty())
            .put("serverUrls", JSArray(urls))
            .put("appVersion", host.appVersion)
            .put("versionCode", host.versionCode.toInt())
    }

    /** Asks for the Jobs now: the PWA calls it after saving one or pressing «Ejecutar ahora». */
    @PluginMethod
    fun refreshJobs(call: PluginCall) = answer(call) { host ->
        host.askForJobs()
        JSObject()
    }

    @PluginMethod
    fun configureServer(call: PluginCall) = answer(call) { host ->
        host.configurator.configure(call.getString("url"), call.getString("altUrl"))
        JSObject()
    }

    @PluginMethod
    fun getDeviceStatus(call: PluginCall) = answer(call) { JSObject() }

    @PluginMethod
    fun link(call: PluginCall) = answer(call) { JSObject() }

    @PluginMethod
    fun unlink(call: PluginCall) = answer(call) { JSObject() }

    @PluginMethod
    fun runNow(call: PluginCall) = answer(call) { JSObject() }

    @PluginMethod
    fun stopRun(call: PluginCall) = answer(call) { JSObject() }

    /** Resolves once the sign-in screen closes with an answer, which `authCallback` carries. */
    @PluginMethod
    fun openAuthorization(call: PluginCall) = guarded(call) { host ->
        if (!signIn.compareAndSet(null, call)) throw BridgeError("cancelled_by_user")
        try {
            val servers = host.configurator.serverUrls()
            if (servers.isEmpty()) throw BridgeError("not_configured")
            val url = AuthorizationPolicy.authorizationUrl(call.getString("url").orEmpty(), servers, host.allowLoopbackHttp)
                ?: throw BridgeError("invalid_server_url")
            val intent = Intent()
                .setClassName(host.packageName, AuthorizationContract.ACTIVITY)
                .putExtra(AuthorizationContract.EXTRA_URL, url)
                .putStringArrayListExtra(AuthorizationContract.EXTRA_SERVERS, ArrayList(servers))
            host.launchSignIn(call, intent)
        } catch (error: Exception) {
            signIn.set(null)
            throw error
        }
    }

    // The activity result API of Capacitor needs `androidx.activity`, which this module does not declare.
    @Suppress("OVERRIDE_DEPRECATION")
    override fun handleOnActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        if (requestCode == SIGN_IN_REQUEST) onSignInResult(resultCode, data)
    }

    internal fun onSignInResult(resultCode: Int, data: Intent?) {
        val call = signIn.getAndSet(null)
        val callback = data?.getStringExtra(AuthorizationContract.EXTRA_CALLBACK)?.takeIf { resultCode == Activity.RESULT_OK }
        if (callback == null) {
            call?.reject("cancelled_by_user", "cancelled_by_user")
            return
        }
        // Retained: the page may have been loaded again while the sign-in was on screen.
        notifyListeners("authCallback", JSObject().put("url", callback), true)
        call?.resolve()
    }

    internal fun onNavigationIntent(intent: Intent?) = Unit

    override fun handleOnDestroy() {
        shell?.scope?.cancel()
        shell = null
    }

    private fun answer(call: PluginCall, action: suspend (ShellHost) -> JSObject) =
        guarded(call) { host -> call.resolve(action(host)) }

    /** Without `WEB_MESSAGE_LISTENER` the bridge would fall back to an interface open to any frame (§3.5). */
    private fun guarded(call: PluginCall, action: suspend (ShellHost) -> Unit) {
        val host = shell ?: createHost().also { shell = it }
        if (!host.bridgeSupported()) {
            call.reject("bridge_unsupported", "bridge_unsupported")
            return
        }
        host.scope.launch {
            try {
                action(host)
            } catch (error: BridgeError) {
                call.reject(error.code, error.code)
            } catch (error: Exception) {
                call.reject("Unexpected error: ${error.javaClass.simpleName}")
            }
        }
    }

    // The replacement is an androidx.activity result launcher, and this module does not declare that library.
    @Suppress("DEPRECATION")
    private fun createHost(): ShellHost {
        val application = context.applicationContext
        val info = application.packageManager.getPackageInfo(application.packageName, 0)
        val graph = AgentGraph.of(application)
        return ShellHost(
            { WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER) },
            graph.configurator(NativeServerConfirmation { context as? Activity }),
            info.versionName.orEmpty(),
            info.longVersionCode,
            CoroutineScope(SupervisorJob() + Dispatchers.Default),
            application.packageName,
            graph.allowLoopbackHttp,
            { call, intent -> startActivityForResult(call, intent, SIGN_IN_REQUEST) },
            graph::ensurePeriodicTick,
            // A failure of the network is left to the periodic tick.
            { graph.jobs.refresh() },
        )
    }
}
