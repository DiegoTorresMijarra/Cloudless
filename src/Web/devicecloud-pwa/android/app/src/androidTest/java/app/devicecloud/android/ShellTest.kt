package app.devicecloud.android

import android.app.Instrumentation
import android.content.Intent
import android.content.IntentFilter
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.webkit.WebViewFeature
import androidx.test.platform.app.InstrumentationRegistry
import app.devicecloud.backup.bridge.WebViewNotice
import java.util.Collections
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** The guarantees of app-android.md §3 and §14 that only a real WebView and system can show. */
@RunWith(AndroidJUnit4::class)
class ShellTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private lateinit var scenario: ActivityScenario<MainActivity>
    private lateinit var shell: Shell
    private lateinit var console: ConsoleErrors

    /** The console errors that the running test provokes on purpose. Any other one fails it. */
    private val expectedErrors = mutableListOf<String>()

    @Before
    fun start() {
        // With an older WebView there is no app to drive: WebViewNoticeTest.
        assumeTrue("This WebView cannot run the app", WebViewNotice.current() == null)
        console = ConsoleErrors()
        // Not the launcher Intent: the instrumentation may start the Activity on top of one of its own.
        scenario = ActivityScenario.launch(Intent(instrumentation.targetContext, MainActivity::class.java))
        shell = Shell(scenario)
        shell.waitForApp()
    }

    @After
    fun stop() {
        if (!::scenario.isInitialized) return
        try {
            assertEquals("Console errors of the page", emptyList<String>(), console.unexpected(expectedErrors))
        } finally {
            scenario.close()
        }
    }

    @Test
    fun theFirstStartPaintsTheApp() = shell.waitUntil("the app on the screen") { shell.evaluate(PAINTED) == true }

    @Test
    fun theDocumentCarriesTheCspAndTheBridgeWorks() {
        val csp = shell.await("fetch('/').then(r => r.headers.get('content-security-policy'))")

        assertTrue(csp, csp.contains("script-src 'self'") && csp.contains("frame-src 'none'"))
        // The header is enforced on the document: an inline script does not run.
        expectedErrors += listOf("'TrustedScript' assignment", "Refused to execute inline event handler")
        // With Trusted Types the assignment throws. Uncaught, the page would report it as its own "Script error.".
        shell.evaluate(
            "const s = document.createElement('div'); document.body.appendChild(s); " +
                "try { s.setAttribute('onclick', 'window.__inline = true'); } catch {} s.click(); 0",
        )
        assertEquals(false, shell.evaluate("window.__inline === true"))
    }

    @Test
    fun theBridgeAnswersTheApp() {
        assumeTrue(NEEDS_LISTENER, WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER))

        assertEquals("0.1.0", shell.await(APP_VERSION))
    }

    @Test
    fun theBridgeReportsTheStatusOfTheDevice() {
        assumeTrue(NEEDS_LISTENER, WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER))

        val status = shell.await("Capacitor.Plugins.DeviceCloudBackup.getDeviceStatus().then(JSON.stringify)")

        assertTrue(status, "\"jobs\":" in status && "\"notificationsAllowed\":" in status)
    }

    @Test
    fun aReloadOfANestedRoutePaintsTheApp() {
        shell.evaluate("window.__before = true; history.pushState(null, '', '/setup/server'); location.reload(); 0")

        shell.waitUntil { shell.evaluate("!window.__before && $PAINTED") == true }
    }

    @Test
    fun anExternalLinkOpensInTheSystemBrowser() {
        val filter = IntentFilter(Intent.ACTION_VIEW).apply {
            addCategory(Intent.CATEGORY_BROWSABLE)
            addDataScheme("https")
        }
        val browser = instrumentation.addMonitor(filter, Instrumentation.ActivityResult(0, null), true)

        try {
            shell.evaluate("window.open('https://example.com/a', '_blank'); 0")
            shell.waitUntil { browser.hits == 1 }

            assertEquals("https://localhost", shell.evaluate("location.origin"))
        } finally {
            instrumentation.removeMonitor(browser)
        }
    }

    @Test
    fun otherSchemesNeverReplaceTheApp() {
        val started = Collections.synchronizedList(mutableListOf<Intent>())
        // Sees every Activity the app tries to start and lets none of them through.
        val everything = object : Instrumentation.ActivityMonitor() {
            override fun onStartActivity(intent: Intent): Instrumentation.ActivityResult {
                started += intent
                return Instrumentation.ActivityResult(0, null)
            }
        }
        instrumentation.addMonitor(everything)
        expectedErrors += "Not allowed to navigate top frame to data URL"

        try {
            listOf("data:text/html,x", "blob:https://localhost/1", "intent://x#Intent;end").forEachIndexed { i, url ->
                shell.evaluate("location.href = '$url'; 0")
                // A later navigation of the app proves that this one has been decided.
                shell.evaluate("location.href = '/after-$i'; 0")
                shell.waitUntil { shell.evaluate("location.pathname") == "/after-$i" }
                shell.waitForApp()

                assertEquals(url, "https://localhost", shell.evaluate("location.origin"))
                assertEquals(url, emptyList<Intent>(), started.toList())
            }
        } finally {
            instrumentation.removeMonitor(everything)
        }
    }

    @Test
    fun capacitorsWebViewPluginIsReplaced() {
        expectedErrors += REJECTED_CALL

        assertEquals("error:UNIMPLEMENTED", shell.await("Capacitor.Plugins.WebView.setServerBasePath({ path: '/sdcard/x' })"))
    }

    /** Asks the native side: `registerPlugin` answers from the script of the app. */
    @Test
    fun capacitorHttpAndCookiesAreNotImplemented() {
        val calls = listOf(
            "'CapacitorHttp', 'request', { url: 'https://localhost/x', method: 'GET' }",
            "'CapacitorCookies', 'getCookies', {}",
        )
        expectedErrors += REJECTED_CALL

        assertEquals(
            listOf("unable to find plugin : CapacitorHttp", "unable to find plugin : CapacitorCookies"),
            calls.map { shell.await("Capacitor.nativePromise($it).then(() => 'answered', e => e.message)") },
        )
        // Nor the interfaces that each of them adds to the WebView when it loads.
        assertEquals(
            "undefined,undefined",
            shell.evaluate("[typeof window.CapacitorHttpAndroidInterface, typeof window.CapacitorCookiesAndroidInterface].join()"),
        )
    }

    @Test
    fun onlyTheShellPluginsReachTheBridge() = assertEquals(
        "DeviceCloudBackup,SystemBars,WebView",
        shell.evaluate("Capacitor.PluginHeaders.map((header) => header.name).sort().join()"),
    )

    @Test
    fun capacitorsSystemBarsPluginIsReplaced() {
        expectedErrors += REJECTED_CALL

        assertEquals("error:UNIMPLEMENTED", shell.await("Capacitor.Plugins.SystemBars.hide({})"))
    }

    private companion object {
        const val PAINTED =
            "document.readyState === 'complete' && !!document.querySelector('app-root')?.firstElementChild"

        /** What the bridge of a debug build writes of a plugin call that fails. */
        const val REJECTED_CALL = "[object Object]"
        const val APP_VERSION = "Capacitor.Plugins.DeviceCloudBackup.getShellConfig().then(c => c.appVersion)"
        const val NEEDS_LISTENER = "The bridge needs WEB_MESSAGE_LISTENER, which this WebView does not have"
    }
}
