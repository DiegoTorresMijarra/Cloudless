package app.devicecloud.backup.bridge

import android.Manifest
import android.app.Activity
import android.content.Intent
import android.os.Build
import android.os.Handler
import android.os.Looper
import androidx.webkit.WebViewFeature
import app.devicecloud.backup.platform.PathAccess
import app.devicecloud.engine.platform.RunProgress
import app.devicecloud.engine.session.UnlinkMode
import com.getcapacitor.JSArray
import com.getcapacitor.JSObject
import com.getcapacitor.Plugin
import com.getcapacitor.PluginCall
import com.getcapacitor.PluginMethod
import com.getcapacitor.annotation.CapacitorPlugin
import com.getcapacitor.annotation.Permission
import com.getcapacitor.annotation.PermissionCallback
import java.util.concurrent.atomic.AtomicReference
import kotlin.coroutines.resume
import kotlin.coroutines.suspendCoroutine
import kotlin.time.Duration.Companion.seconds
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.emptyFlow
import kotlinx.coroutines.launch

/** What the plugin needs from the app; tests replace it. */
internal class ShellHost(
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
    val updates: () -> UpdateBridge? = { null },
    val linker: DeviceLinker? = null,
    val status: suspend () -> JSObject = { JSObject() },
    /** Outlives the activity: a link that waits for its answer has to end confirmed or rejected. */
    val linkScope: CoroutineScope = scope,
    val runControl: RunCommands? = null,
    val runProgress: Flow<RunProgress> = emptyFlow(),
    /** Between two `runProgress` events (§9). */
    val progressGap: suspend () -> Unit = { delay(1.seconds) },
    val statusChanges: Flow<Unit> = emptyFlow(),
    val sources: SourceDialogs? = null,
    val startSettings: (Intent) -> Unit = {},
    val phone: PhoneDialogs? = null,
    /** Before each call runs; a test that holds the main thread while it waits for the answer replaces it. */
    val afterTheMessage: suspend () -> Unit = ::afterTheMessage,
)

/**
 * Capacitor 8.7.2 hands a message of the page to the plugin before it sets the reply proxy of that page, both
 * in one task of the main thread. An answer sent in between goes to the previous document and is lost: the
 * first call of a reloaded page would never end.
 */
private suspend fun afterTheMessage() {
    val main = Looper.getMainLooper()
    if (Looper.myLooper() == main) return
    suspendCoroutine { continuation -> Handler(main).post { continuation.resume(Unit) } }
}

/** «Ejecutar ahora» and «Detener» (app-android.md §7.1 and §7.5). */
interface RunCommands {
    suspend fun runNow(jobId: String?)

    suspend fun stop()
}

private const val SIGN_IN_REQUEST = 0x0a17
internal const val PICK_REQUEST = 0x0a18
internal const val PHONE_REQUEST = 0x0a19
private const val NOTIFICATIONS = "notifications"

/** Bridge between the PWA and the engine (app-android.md §2.1). Methods arrive with later issues. */
@CapacitorPlugin(
    name = "DeviceCloudBackup",
    requestCodes = [SIGN_IN_REQUEST, PICK_REQUEST, PHONE_REQUEST],
    permissions = [
        Permission(alias = NOTIFICATIONS, strings = [Manifest.permission.POST_NOTIFICATIONS]),
        Permission(
            alias = "mediaLegacy",
            strings = [Manifest.permission.READ_EXTERNAL_STORAGE, Manifest.permission.ACCESS_MEDIA_LOCATION],
        ),
        Permission(
            alias = "media33",
            strings = [
                Manifest.permission.READ_MEDIA_IMAGES,
                Manifest.permission.READ_MEDIA_VIDEO,
                Manifest.permission.ACCESS_MEDIA_LOCATION,
            ],
        ),
        Permission(
            alias = "media34",
            strings = [
                Manifest.permission.READ_MEDIA_IMAGES,
                Manifest.permission.READ_MEDIA_VIDEO,
                Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED,
                Manifest.permission.ACCESS_MEDIA_LOCATION,
            ],
        ),
    ],
)
class DeviceCloudBackupPlugin : Plugin() {
    internal var shell: ShellHost? = null
    private val signIn = AtomicReference<PluginCall?>()

    override fun load() {
        val host = shell ?: createHost().also { shell = it }
        host.ensureTick()
        host.scope.launch { host.updates()?.checkQuietly() }
        host.scope.launch { tellProgress(host) }
        host.scope.launch { host.statusChanges.collect { statusChanged() } }
        // The activity may have been opened by a notification.
        onNavigationIntent((bridge?.context as? Activity)?.intent)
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
        statusChanged()
        JSObject()
    }

    @PluginMethod
    fun checkForUpdate(call: PluginCall) = answer(call) { host -> checkNotNull(host.updates()).check() }

    @PluginMethod
    fun downloadUpdate(call: PluginCall) = answer(call) { host -> checkNotNull(host.updates()).download() }

    @PluginMethod
    fun installUpdate(call: PluginCall) = answer(call) { host -> checkNotNull(host.updates()).install() }

    @PluginMethod
    fun configureServer(call: PluginCall) = answer(call) { host ->
        host.configurator.configure(call.getString("url"), call.getString("altUrl"))
        JSObject()
    }

    /** Reads local state only, so it also answers where the rest of the bridge is off (§3.5). */
    @PluginMethod
    fun getDeviceStatus(call: PluginCall) =
        guarded(call, requireBridge = false) { host -> call.resolve(host.status()) }

    /** The page only brings the code and a name; the account that is confirmed is the one the server answers. */
    @PluginMethod
    fun link(call: PluginCall) = changingTheLink(call) { linker ->
        val deviceId = linker.link(
            call.getString("code").orEmpty(),
            call.getString("deviceName").orEmpty(),
            call.getString("relinkDeviceId")?.takeIf { it.isNotEmpty() },
        )
        JSObject().put("deviceId", deviceId)
    }

    @PluginMethod
    fun unlink(call: PluginCall) = changingTheLink(call) { linker ->
        val mode = when (call.data.opt("mode")) {
            null, "relink" -> UnlinkMode.Relink
            "revoke" -> UnlinkMode.Revoke
            "local" -> UnlinkMode.Local
            else -> throw BridgeError(null)
        }
        linker.unlink(mode)
        JSObject()
    }

    @PluginMethod
    fun runNow(call: PluginCall) = controllingRuns(call) { runs -> runs.runNow(call.getString("jobId")) }

    @PluginMethod
    fun stopRun(call: PluginCall) = controllingRuns(call) { runs -> runs.stop() }

    /** The pickers and the permission dialog end their call when Android answers, not here. */
    @PluginMethod
    fun pickFolder(call: PluginCall) = choosingSources(call) { sources, _ -> sources.pick(call, PickKind.Folder) }

    @PluginMethod
    fun pickDocument(call: PluginCall) = choosingSources(call) { sources, _ -> sources.pick(call, PickKind.Document) }

    @PluginMethod
    fun requestMediaAccess(call: PluginCall) = choosingSources(call) { sources, _ -> sources.requestMedia(call) }

    @PermissionCallback
    fun onMediaPermissions(call: PluginCall) {
        shell?.sources?.onMediaAnswered(call)
    }

    @PluginMethod
    fun getAllFilesAccess(call: PluginCall) = choosingSources(call) { sources, _ -> call.resolve(sources.allFilesAccess()) }

    @PluginMethod
    fun openAllFilesAccessSettings(call: PluginCall) = choosingSources(call) { sources, host ->
        sources.openAllFilesSettings(host.startSettings)
        call.resolve()
    }

    @PluginMethod
    fun requestBatteryExemption(call: PluginCall) = askingAboutThisPhone(call) { it.batteryExemption(call) }

    @PluginMethod
    fun requestNotificationPermission(call: PluginCall) = askingAboutThisPhone(call) { it.notificationPermission(call) }

    @PluginMethod
    fun openNotificationSettings(call: PluginCall) = askingAboutThisPhone(call) { it.notificationSettings(call) }

    @PermissionCallback
    fun onNotificationPermission(call: PluginCall) {
        shell?.phone?.onClosed()
    }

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
        onResult(requestCode, resultCode, data)
    }

    internal fun onResult(requestCode: Int, resultCode: Int, data: Intent?) {
        if (requestCode == SIGN_IN_REQUEST) onSignInResult(resultCode, data)
        if (requestCode == PICK_REQUEST) shell?.sources?.onPicked(resultCode, data)
        if (requestCode == PHONE_REQUEST) shell?.phone?.onClosed()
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

    override fun handleOnNewIntent(intent: Intent?) = onNavigationIntent(intent)

    /** Retained: the page may not be listening yet when the app is opened from a notification. */
    internal fun onNavigationIntent(intent: Intent?) {
        navigateEvent(intent)?.let { notifyListeners("navigate", it, true) }
    }

    /** The latest report of each gap: the ones it replaces are not worth an event (§9). */
    private suspend fun tellProgress(host: ShellHost) = host.runProgress.collect {
        val event = JSObject()
            .put("jobId", it.jobId)
            .put("phase", it.phase.name.lowercase())
            .put("files", it.filesDone)
            .put("bytes", it.bytesDone)
        notifyListeners("runProgress", event)
        host.progressGap()
    }

    private fun statusChanged() = notifyListeners("statusChanged", JSObject())

    /** In a scope that outlives the activity, so that a link never stays half way. */
    private fun changingTheLink(call: PluginCall, action: suspend (DeviceLinker) -> JSObject) =
        guarded(call, scope = { it.linkScope }) { host ->
            val linker = host.linker ?: return@guarded call.unimplemented()
            val result = try {
                action(linker)
            } finally {
                statusChanged()
            }
            call.resolve(result)
        }

    private fun controllingRuns(call: PluginCall, action: suspend (RunCommands) -> Unit) = guarded(call) { host ->
        val runs = host.runControl ?: return@guarded call.unimplemented()
        action(runs)
        call.resolve()
    }

    private fun choosingSources(call: PluginCall, action: (SourceDialogs, ShellHost) -> Unit) = guarded(call) { host ->
        val sources = host.sources ?: return@guarded call.unimplemented()
        action(sources, host)
    }

    override fun handleOnDestroy() {
        shell?.sources?.dispose()
        shell?.phone?.dispose()
        shell?.scope?.cancel()
        shell = null
    }

    private fun askingAboutThisPhone(call: PluginCall, action: (PhoneDialogs) -> Unit) = guarded(call) { host ->
        val phone = host.phone ?: return@guarded call.unimplemented()
        action(phone)
    }

    private fun answer(call: PluginCall, action: suspend (ShellHost) -> JSObject) =
        guarded(call) { host -> call.resolve(action(host)) }

    /** Without `WEB_MESSAGE_LISTENER` the bridge would fall back to an interface open to any frame (§3.5). */
    private fun guarded(
        call: PluginCall,
        requireBridge: Boolean = true,
        scope: (ShellHost) -> CoroutineScope = { it.scope },
        action: suspend (ShellHost) -> Unit,
    ) {
        val host = shell ?: createHost().also { shell = it }
        if (requireBridge && !host.bridgeSupported()) {
            call.reject("bridge_unsupported", "bridge_unsupported")
            return
        }
        scope(host).launch {
            try {
                host.afterTheMessage()
                action(host)
            } catch (error: BridgeError) {
                val code = error.code
                if (code != null && error.data == null) {
                    call.reject(code, code)
                } else {
                    call.reject(code ?: "Not possible in this state", code, error.data ?: JSObject())
                }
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
            { graph.refreshJobs() },
            updates = { graph.updateBridge { context as? Activity } },
            linker = graph.linker(NativeLinkConfirmation { context as? Activity }, Build.MODEL.orEmpty()),
            status = graph.statusReport()::read,
            linkScope = graph.processScope,
            runControl = AgentRunCommands(graph),
            runProgress = graph.runProgress,
            statusChanges = graph.statusChanges,
            sources = SourceDialogs(
                application,
                PathAccess(application),
                graph.dialogOpen,
                { call, intent -> startActivityForResult(call, intent, PICK_REQUEST) },
                { call, alias -> requestPermissionForAliases(arrayOf(alias), call, "onMediaPermissions") },
                { permission -> (context as? Activity)?.shouldShowRequestPermissionRationale(permission) == false },
            ),
            startSettings = { (context as? Activity)?.startActivity(it) },
            phone = PhoneDialogs(
                application,
                graph.dialogOpen,
                { call, intent -> startActivityForResult(call, intent, PHONE_REQUEST) },
                { call -> requestPermissionForAliases(arrayOf(NOTIFICATIONS), call, "onNotificationPermission") },
            ),
        )
    }
}
