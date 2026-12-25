package app.devicecloud.backup.bridge

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.os.Looper
import androidx.test.core.app.ApplicationProvider
import app.devicecloud.backup.platform.PathAccess
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import com.getcapacitor.JSObject
import com.getcapacitor.PluginCall
import com.getcapacitor.PluginMethod
import com.getcapacitor.annotation.CapacitorPlugin
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.concurrent.thread
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf

@RunWith(RobolectricTestRunner::class)
class DeviceCloudBackupPluginTest {
    private var supported = true
    private var asked = 0
    private val launched = mutableListOf<Intent>()
    private var ticksEnsured = 0
    private var refreshed = 0
    private val context = ApplicationProvider.getApplicationContext<Context>()
    private val pickers = mutableListOf<Intent>()
    private val settings = mutableListOf<Intent>()
    private val sources = SourceDialogs(
        context,
        object : PathAccess(context) {
            override fun canRead() = false
        },
        AtomicBoolean(),
        launchPicker = { _, intent -> pickers.add(intent) },
        requestMedia = { _, _ -> },
        blocked = { false },
    )
    private val plugin = DeviceCloudBackupPlugin().apply {
        shell = ShellHost(
            { supported },
            ShellConfigurator(InMemoryEngineStateStore(), { null }, { true }, { asked++; true }, false),
            "0.1.0",
            1L,
            CoroutineScope(Dispatchers.Unconfined),
            launchSignIn = { _, intent -> launched.add(intent) },
            ensureTick = { ticksEnsured++ },
            askForJobs = { refreshed++ },
            sources = sources,
            startSettings = { settings.add(it) },
        )
    }

    private fun configure(url: String) = RecordingCall(JSObject().put("url", url)).also(plugin::configureServer)

    private fun shellConfig() = RecordingCall().also(plugin::getShellConfig)

    /** Capacitor 8.7.2 sets the reply proxy of a page after handing over its first message, on the main thread. */
    @Test
    fun answersACallOnlyOnceTheMainThreadIsDoneWithTheMessageThatBroughtIt() {
        val call = RecordingCall()

        thread { plugin.getShellConfig(call) }.join()
        val whileTheMessageIsBeingHandled = call.ended
        shadowOf(Looper.getMainLooper()).idle()

        assertEquals(listOf(0, 1), listOf(whileTheMessageIsBeingHandled, call.ended))
    }

    @Test
    fun openingTheShellSchedulesTheTickAgain() {
        plugin.load()

        assertEquals(1, ticksEnsured)
    }

    @Test
    fun asksForTheJobsWhenThePwaRefreshesThem() {
        val call = RecordingCall().also(plugin::refreshJobs)

        assertEquals(listOf(1, 1, null), listOf(refreshed, call.ended, call.code))
    }

    @Test
    fun isRegisteredAsDeviceCloudBackup() {
        val annotation = DeviceCloudBackupPlugin::class.java.getAnnotation(CapacitorPlugin::class.java)

        assertEquals("DeviceCloudBackup", annotation?.name)
    }

    @Test
    fun reportsAnAppThatIsNotConfigured() {
        val result = shellConfig().resolved

        assertEquals(
            listOf(false, "[]", "0.1.0", 1),
            listOf(
                result?.opt("configured"),
                result?.opt("serverUrls")?.toString(),
                result?.opt("appVersion"),
                result?.opt("versionCode"),
            ),
        )
    }

    @Test
    fun reportsTheConfiguredServerAfterConfiguringIt() {
        val call = configure("https://nas.local:8443")

        assertEquals(1 to null, call.ended to call.code)
        val result = shellConfig().resolved
        assertEquals(true, result?.opt("configured"))
        assertEquals("""["https:\/\/nas.local:8443"]""", result?.opt("serverUrls")?.toString())
    }

    @Test
    fun rejectsWithTheCodeOfTheFailure() = assertEquals("invalid_server_url", configure("http://nas.local").code)

    @Test
    fun refusesEverythingWithoutWebMessageListener() {
        supported = false

        assertEquals("bridge_unsupported", configure("https://nas.local:8443").code)
        assertEquals("bridge_unsupported", shellConfig().code)
        assertEquals(0, asked)
    }

    private val authorization = "https://nas.local:8443/connect/authorize?client_id=devicecloud-android" +
        "&redirect_uri=https%3A%2F%2Fapp.devicecloud.invalid%2Foauth%2Fcallback"

    private fun open(url: String) =
        RecordingCall(JSObject().put("url", url)).also(plugin::openAuthorization)

    private fun listen() = RecordingCall(JSObject().put("eventName", "authCallback")).also(plugin::addListener)

    private fun signedIn(url: String) =
        plugin.onSignInResult(Activity.RESULT_OK, Intent().putExtra(AuthorizationContract.EXTRA_CALLBACK, url))

    @Test
    fun opensTheSignInActivityForTheConfiguredServer() {
        configure("https://nas.local:8443")

        val call = open(authorization)

        val intent = launched.singleOrNull()
        assertEquals(
            listOf("app.devicecloud.android.AuthActivity", authorization, listOf("https://nas.local:8443")),
            listOf(
                intent?.component?.className,
                intent?.getStringExtra(AuthorizationContract.EXTRA_URL),
                intent?.getStringArrayListExtra(AuthorizationContract.EXTRA_SERVERS),
            ),
        )
        // It stays open until the Activity closes.
        assertEquals(0, call.ended)
    }

    @Test
    fun emitsTheCallbackAndResolves() {
        configure("https://nas.local:8443")
        val listener = listen()
        val call = open(authorization)

        signedIn("https://app.devicecloud.invalid/oauth/callback?code=a&state=s")

        assertEquals("https://app.devicecloud.invalid/oauth/callback?code=a&state=s", listener.resolved?.opt("url"))
        assertEquals(1 to null, call.ended to call.code)
    }

    @Test
    fun closingWithoutResultIsACancellationThatCanBeRetried() {
        configure("https://nas.local:8443")
        val listener = listen()
        val call = open(authorization)

        plugin.onSignInResult(Activity.RESULT_CANCELED, null)
        open(authorization)

        assertEquals("cancelled_by_user", call.code)
        assertEquals(0 to 2, listener.ended to launched.size)
    }

    @Test
    fun aSecondSignInDoesNotStackAnotherActivity() {
        configure("https://nas.local:8443")
        open(authorization)

        val second = open(authorization)

        assertEquals("cancelled_by_user" to 1, second.code to launched.size)
    }

    @Test
    fun opensNothingForAUrlOfAnotherServer() {
        configure("https://nas.local:8443")

        val call = open(authorization.replace("nas.local:8443", "evil.example"))

        assertEquals("invalid_server_url" to 0, call.code to launched.size)
    }

    @Test
    fun cannotSignInWithoutAServer() {
        val call = open(authorization)

        assertEquals("not_configured" to 0, call.code to launched.size)
    }

    private fun picked(method: (PluginCall) -> Unit): RecordingCall {
        val call = RecordingCall().also(method)
        plugin.onResult(PICK_REQUEST, Activity.RESULT_CANCELED, null)
        return call
    }

    @Test
    fun thePickersOpenAndTheirResultEndsTheCall() {
        val codes = listOf(picked(plugin::pickFolder).code, picked(plugin::pickDocument).code)

        assertEquals(
            listOf(Intent.ACTION_OPEN_DOCUMENT_TREE, Intent.ACTION_OPEN_DOCUMENT) to listOf("cancelled_by_user", "cancelled_by_user"),
            pickers.map { it.action } to codes,
        )
    }

    @Test
    fun aDestroyedScreenEndsThePickerItOpened() {
        val call = RecordingCall().also(plugin::pickFolder)

        DeviceCloudBackupPlugin::class.java.getDeclaredMethod("handleOnDestroy")
            .apply { isAccessible = true }
            .invoke(plugin)

        assertEquals(1 to "cancelled_by_user", call.ended to call.code)
    }

    @Test
    fun answersAboutAllFilesAccessAndOpensItsScreen() {
        val access = RecordingCall().also(plugin::getAllFilesAccess)
        val opened = RecordingCall().also(plugin::openAllFilesAccessSettings)

        assertEquals(
            listOf(true, 1, 1),
            listOf(access.resolved?.has("granted"), opened.ended, settings.size),
        )
    }

    @Test
    fun theSourcesAlsoNeedWebMessageListener() {
        supported = false

        val codes = listOf(
            plugin::pickFolder, plugin::pickDocument, plugin::requestMediaAccess,
            plugin::getAllFilesAccess, plugin::openAllFilesAccessSettings,
        ).map { method -> RecordingCall().also { method(it) }.code }

        assertEquals(List(5) { "bridge_unsupported" } to 0, codes to pickers.size + settings.size)
    }

    /** Each media alias asks for the media of its Android version, and with them for their location. */
    @Test
    fun declaresThePermissionsOfMediaOfEveryVersion() {
        val declared = DeviceCloudBackupPlugin::class.java.getAnnotation(CapacitorPlugin::class.java)
            ?.permissions.orEmpty()
            .associate { permission -> permission.alias to permission.strings.map { it.substringAfterLast('.') }.toSet() }

        assertEquals(
            mapOf(
                "notifications" to setOf("POST_NOTIFICATIONS"),
                "mediaLegacy" to setOf("READ_EXTERNAL_STORAGE", "ACCESS_MEDIA_LOCATION"),
                "media33" to setOf("READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO", "ACCESS_MEDIA_LOCATION"),
                "media34" to setOf(
                    "READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO", "READ_MEDIA_VISUAL_USER_SELECTED", "ACCESS_MEDIA_LOCATION",
                ),
            ),
            declared,
        )
    }

    @Test
    fun exposesItsMethodsToCapacitor() = assertEquals(
        setOf(
            "getShellConfig", "configureServer", "openAuthorization", "refreshJobs", "getDeviceStatus", "link", "unlink",
            "runNow", "stopRun", "checkForUpdate", "downloadUpdate", "installUpdate",
            "pickFolder", "pickDocument", "requestMediaAccess", "getAllFilesAccess", "openAllFilesAccessSettings",
            "requestBatteryExemption", "requestNotificationPermission", "openNotificationSettings",
        ),
        DeviceCloudBackupPlugin::class.java.declaredMethods
            .filter { it.isAnnotationPresent(PluginMethod::class.java) }
            .map { it.name }
            .toSet(),
    )
}
