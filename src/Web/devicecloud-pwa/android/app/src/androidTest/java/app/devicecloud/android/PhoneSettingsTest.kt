package app.devicecloud.android

import android.content.Intent
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.webkit.WebViewFeature
import app.devicecloud.backup.bridge.WebViewNotice
import app.devicecloud.testing.Screen
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** The battery dialog of the system, reached from the page through the real bridge (app-android.md §7.4). */
@RunWith(AndroidJUnit4::class)
class PhoneSettingsTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val device = UiDevice.getInstance(instrumentation)
    private val name = instrumentation.targetContext.packageName
    private lateinit var scenario: ActivityScenario<MainActivity>
    private lateinit var shell: Shell

    @Before
    fun start() {
        assumeTrue("This WebView cannot run the app", WebViewNotice.current() == null)
        assumeTrue("No bridge", WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER))
        run("dumpsys deviceidle whitelist -$name")
        scenario = ActivityScenario.launch(Intent(instrumentation.targetContext, MainActivity::class.java))
        shell = Shell(scenario)
        shell.waitForApp()
    }

    @After
    fun stop() {
        if (!::scenario.isInitialized) return
        scenario.close()
        run("dumpsys deviceidle whitelist -$name")
    }

    @Test
    fun acceptingTheDialogTakesTheAppOutOfBatteryOptimization() {
        answerDialog("android:id/button1")

        assertEquals(true, exempt())
    }

    @Test
    fun rejectingItEndsTheCallAndChangesNothing() {
        answerDialog("android:id/button2")

        assertEquals(false, exempt())
    }

    /** Asks from the page, presses [button] of the dialog and waits for the call to end. */
    private fun answerDialog(button: String) {
        shell.evaluate(
            "window.__battery = null; Capacitor.Plugins.DeviceCloudBackup.requestBatteryExemption()" +
                ".then(() => window.__battery = 'closed', e => window.__battery = e.code); 0",
        )
        val deadline = SystemClock.elapsedRealtime() + DIALOG_TIMEOUT_MILLIS
        while (shell.evaluate("window.__battery") !is String) {
            check(SystemClock.elapsedRealtime() < deadline) { "The dialog did not end. ${Screen.describe("battery")}" }
            runCatching { device.findObject(By.res(button).enabled(true))?.click() } // It may redraw meanwhile.
            device.waitForIdle()
        }
        assertEquals("closed", shell.evaluate("window.__battery"))
    }

    private fun exempt() = run("dumpsys deviceidle whitelist").lineSequence().any { name in it.split(',') }

    private fun run(command: String): String =
        ParcelFileDescriptor.AutoCloseInputStream(instrumentation.uiAutomation.executeShellCommand(command))
            .use { it.readBytes().decodeToString() }

    private companion object {
        const val DIALOG_TIMEOUT_MILLIS = 30_000L
    }
}
