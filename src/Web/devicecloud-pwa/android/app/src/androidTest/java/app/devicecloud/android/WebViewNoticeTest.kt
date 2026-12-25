package app.devicecloud.android

import android.content.Intent
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import app.devicecloud.backup.bridge.WebViewNotice
import app.devicecloud.backup.bridge.WebViewProblem
import app.devicecloud.testing.Screen
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith

/** The notice of app-android.md §3.5 on an image whose WebView is older than the app needs (API 29: 74). */
@RunWith(AndroidJUnit4::class)
class WebViewNoticeTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()

    @Test
    fun anOldWebViewShowsTheNoticeInsteadOfABlankApp() {
        assumeTrue("This WebView runs the app", WebViewNotice.current() is WebViewProblem.TooOld)
        val device = UiDevice.getInstance(instrumentation)

        // Whatever ran before may have left the screen off or locked.
        device.executeShellCommand("input keyevent KEYCODE_WAKEUP")
        device.executeShellCommand("wm dismiss-keyguard")

        ActivityScenario.launch<MainActivity>(Intent(instrumentation.targetContext, MainActivity::class.java))
            .use { scenario ->
                listOf("Actualiza el WebView", "Android System WebView").forEach { text ->
                    // An old WebView may give the text of a page as the description of its node.
                    val shown = device.wait({ it.hasObject(By.textContains(text)) || it.hasObject(By.descContains(text)) }, 30_000)
                    assertTrue("No '$text'. ${Screen.describe("webview-notice")}", shown == true)
                }
                scenario.onActivity { assertNull(it.bridge) }
            }
    }
}
