package app.devicecloud.android

import android.Manifest
import android.app.NotificationManager
import android.content.Intent
import android.os.Build
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until
import androidx.webkit.WebViewFeature
import app.devicecloud.backup.bridge.WebViewNotice
import app.devicecloud.backup.platform.AndroidNotifier
import app.devicecloud.engine.platform.AlertKind
import app.devicecloud.engine.platform.EngineAlert
import app.devicecloud.testing.Screen
import org.junit.After
import org.junit.Assert.assertNotNull
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** A tap on an alert, from the shade of the system to the `navigate` event of the page (app-android.md §10). */
@RunWith(AndroidJUnit4::class)
class NotificationTapTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val device = UiDevice.getInstance(instrumentation)
    private val context = instrumentation.targetContext
    private lateinit var scenario: ActivityScenario<MainActivity>
    private lateinit var shell: Shell

    @Before
    fun start() {
        assumeTrue("This WebView cannot run the app", WebViewNotice.current() == null)
        assumeTrue("No bridge", WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER))
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            instrumentation.uiAutomation.grantRuntimePermission(context.packageName, Manifest.permission.POST_NOTIFICATIONS)
        }
        scenario = ActivityScenario.launch(Intent(context, MainActivity::class.java))
        shell = Shell(scenario)
        shell.waitForApp()
    }

    @After
    fun stop() {
        context.getSystemService(NotificationManager::class.java).cancelAll()
        if (::scenario.isInitialized) scenario.close()
    }

    @Test
    fun tappingAnAlertOpensItsScreen() {
        shell.evaluate(
            "window.__route = null; " +
                "Capacitor.Plugins.DeviceCloudBackup.addListener('navigate', e => window.__route = e.route); 0",
        )
        AndroidNotifier(context).alert(EngineAlert(AlertKind.RelinkRequired, "device"))

        device.openNotification()
        val alert = device.wait(Until.findObject(By.text("Vuelve a vincular este dispositivo")), TIMEOUT_MILLIS)
        assertNotNull("No alert in the shade. ${Screen.describe("alert")}", alert)
        alert.click()

        shell.waitUntil("the route of the alert") { shell.evaluate("window.__route") == "relink" }
    }

    private companion object {
        const val TIMEOUT_MILLIS = 30_000L
    }
}
