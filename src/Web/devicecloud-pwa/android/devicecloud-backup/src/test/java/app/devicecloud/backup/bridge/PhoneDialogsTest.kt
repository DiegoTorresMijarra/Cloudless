package app.devicecloud.backup.bridge

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.provider.Settings
import androidx.test.core.app.ApplicationProvider
import app.devicecloud.engine.platform.fakes.InMemoryEngineStateStore
import com.getcapacitor.annotation.CapacitorPlugin
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** The dialogs of «Este móvil» (app-android.md §7.4 and §10, issue 0249). */
@RunWith(RobolectricTestRunner::class)
class PhoneDialogsTest {
    private var supported = true
    private val context = ApplicationProvider.getApplicationContext<Context>()
    private val screens = mutableListOf<Intent>()
    private var permissionRequests = 0
    private val open = AtomicBoolean()
    private val dialogs = PhoneDialogs(context, open, { _, intent -> screens.add(intent) }, { permissionRequests++ })
    private val plugin = DeviceCloudBackupPlugin().apply {
        shell = ShellHost(
            { supported },
            ShellConfigurator(InMemoryEngineStateStore(), { null }, { true }, { true }, false),
            "0.1.0",
            1L,
            CoroutineScope(Dispatchers.Unconfined),
            phone = dialogs,
        )
    }

    private fun closeScreen() = plugin.onResult(PHONE_REQUEST, Activity.RESULT_CANCELED, null)

    @Test
    fun theBatteryExemptionIsAskedToAndroidAndEndsWhenItsDialogCloses() {
        val call = RecordingCall().also(plugin::requestBatteryExemption)
        val before = call.ended
        closeScreen()

        val asked = screens.map { it.action to it.dataString }
        assertEquals(
            listOf(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS to "package:${context.packageName}"),
            asked,
        )
        assertEquals(listOf(0, 1, 0), listOf(before, call.ended, call.resolved?.length()))
    }

    @Test
    fun theNotificationSettingsOfTheAppEndWhenTheirScreenCloses() {
        val call = RecordingCall().also(plugin::openNotificationSettings)
        val before = call.ended
        closeScreen()

        val asked = screens.map { it.action to it.getStringExtra(Settings.EXTRA_APP_PACKAGE) }
        assertEquals(listOf(Settings.ACTION_APP_NOTIFICATION_SETTINGS to context.packageName), asked)
        assertEquals(listOf(0, 1, 0), listOf(before, call.ended, call.resolved?.length()))
    }

    @Test
    @Config(sdk = [33])
    fun theNotificationPermissionIsAskedAndEndsWithEitherAnswer() {
        val call = RecordingCall().also(plugin::requestNotificationPermission)
        val before = call.ended
        plugin.onNotificationPermission(call)

        assertEquals(listOf(1, 0, 1, 0), listOf(permissionRequests, before, call.ended, call.resolved?.length()))
    }

    /** Before Android 13 there is no permission to ask for: only the settings change it. */
    @Test
    @Config(sdk = [32])
    fun beforeAndroid13ThereIsNoNotificationDialog() {
        val call = RecordingCall().also(plugin::requestNotificationPermission)

        assertEquals(listOf(0, 1, 0), listOf(permissionRequests, call.ended, screens.size))
        assertEquals(false, open.get())
    }

    @Test
    @Config(sdk = [33])
    fun onlyOneDialogIsOpenAtATime() {
        RecordingCall().also(plugin::requestBatteryExemption)
        val others = listOf(
            plugin::requestBatteryExemption, plugin::requestNotificationPermission, plugin::openNotificationSettings,
        ).map { method -> RecordingCall().also { method(it) }.code }
        closeScreen()
        val after = RecordingCall().also(plugin::openNotificationSettings)

        assertEquals(List(3) { "cancelled_by_user" }, others)
        assertEquals(listOf(2, 0, null), listOf(screens.size, permissionRequests, after.code))
    }

    @Test
    fun aDestroyedScreenEndsTheDialogItOpened() {
        val call = RecordingCall().also(plugin::requestBatteryExemption)

        DeviceCloudBackupPlugin::class.java.getDeclaredMethod("handleOnDestroy")
            .apply { isAccessible = true }
            .invoke(plugin)

        assertEquals(Triple(1, "cancelled_by_user", false), Triple(call.ended, call.code, open.get()))
    }

    @Test
    fun theyAlsoNeedWebMessageListener() {
        supported = false

        val codes = listOf(
            plugin::requestBatteryExemption, plugin::requestNotificationPermission, plugin::openNotificationSettings,
        ).map { method -> RecordingCall().also { method(it) }.code }

        assertEquals(List(3) { "bridge_unsupported" } to 0, codes to screens.size + permissionRequests)
    }

    @Test
    fun declaresTheNotificationPermission() {
        val declared = DeviceCloudBackupPlugin::class.java.getAnnotation(CapacitorPlugin::class.java)
            ?.permissions.orEmpty()
            .filter { it.alias == "notifications" }
            .flatMap { it.strings.toList() }

        assertEquals(listOf("android.permission.POST_NOTIFICATIONS"), declared)
    }
}
