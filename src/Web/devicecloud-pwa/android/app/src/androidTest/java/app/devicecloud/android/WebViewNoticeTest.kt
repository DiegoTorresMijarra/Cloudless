package app.devicecloud.android

import android.content.Intent
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until
import app.devicecloud.backup.bridge.WebViewNotice
import app.devicecloud.backup.bridge.WebViewProblem
import app.devicecloud.testing.Screen
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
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

        ActivityScenario.launch<MainActivity>(Intent(instrumentation.targetContext, MainActivity::class.java))
            .use { scenario ->
                listOf("Actualiza el WebView", "Android System WebView").forEach { text ->
                    val found = device.wait(Until.findObject(By.textContains(text)), 30_000)
                    assertNotNull("No '$text'. ${Screen.describe("webview-notice")}", found)
                }
                scenario.onActivity { assertNull(it.bridge) }
            }
    }
}
