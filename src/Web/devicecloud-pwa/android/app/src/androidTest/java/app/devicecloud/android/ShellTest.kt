package app.devicecloud.android

import android.app.Instrumentation
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ApplicationInfo
import android.os.ParcelFileDescriptor
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import app.devicecloud.backup.bridge.OpenIdProbe
import java.security.KeyPairGenerator
import java.security.KeyStore
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** The guarantees of app-android.md §3 and §14 that only a real WebView and system can show. */
@RunWith(AndroidJUnit4::class)
class ShellTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private lateinit var scenario: ActivityScenario<MainActivity>
    private lateinit var shell: Shell

    @Before
    fun start() {
        scenario = ActivityScenario.launch(MainActivity::class.java)
        shell = Shell(scenario)
        shell.waitForApp()
    }

    @After
    fun stop() = scenario.close()

    @Test
    fun theDocumentCarriesTheCspAndTheBridgeWorks() {
        val csp = shell.await("fetch('/').then(r => r.headers.get('content-security-policy'))")

        assertTrue(csp, csp.contains("script-src 'self'") && csp.contains("frame-src 'none'"))
        // The header is enforced on the document: an inline script does not run.
        shell.evaluate(
            "const s = document.createElement('div'); document.body.appendChild(s); " +
                "s.setAttribute('onclick', 'window.__inline = true'); s.click(); 0",
        )
        assertEquals(false, shell.evaluate("window.__inline === true"))
        assertEquals("0.1.0", shell.await("Capacitor.Plugins.DeviceCloudBackup.getShellConfig().then(c => c.appVersion)"))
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
        val urls = listOf("data:text/html,x", "blob:https://localhost/1", "intent://x#Intent;end")

        urls.forEach { url -> shell.evaluate("location.href = '$url'; 0") }
        // A later navigation of the app proves that the earlier ones have been decided.
        shell.evaluate("location.href = '/after'; 0")
        shell.waitUntil { shell.evaluate("location.pathname") == "/after" }

        assertEquals("https://localhost", shell.evaluate("location.origin"))
    }

    @Test
    fun capacitorsWebViewPluginIsReplaced() = assertEquals(
        "error:UNIMPLEMENTED",
        shell.await("Capacitor.Plugins.WebView.setServerBasePath({ path: '/sdcard/x' })"),
    )

    @Test
    fun capacitorHttpAndCookiesAreNotImplemented() = assertEquals(
        listOf("error:UNIMPLEMENTED", "error:UNIMPLEMENTED"),
        listOf(
            "Capacitor.registerPlugin('CapacitorHttp').request({ url: 'https://localhost/x', method: 'GET' })",
            "Capacitor.registerPlugin('CapacitorCookies').getCookies()",
        ).map { shell.await(it) },
    )

    @Test
    fun onlyTheShellPluginsReachTheBridge() = assertEquals(
        "DeviceCloudBackup,SystemBars,WebView",
        shell.evaluate("Capacitor.PluginHeaders.map((header) => header.name).sort().join()"),
    )

    @Test
    fun capacitorsSystemBarsPluginIsReplaced() = assertEquals(
        "error:UNIMPLEMENTED",
        shell.await("Capacitor.Plugins.SystemBars.hide({})"),
    )

    @Test
    fun nothingOfTheAppCanBeBackedUp() {
        val application = instrumentation.targetContext.applicationInfo

        assertEquals(0, application.flags and ApplicationInfo.FLAG_ALLOW_BACKUP)
        shellCommand("bmgr enable true")
        val output = shellCommand("bmgr backupnow ${instrumentation.targetContext.packageName}")
        assertFalse(output, output.contains("with result: Success"))
    }

    @Test
    fun aServerWithACertificateOfAnUnknownAuthorityFails() {
        val server = MockWebServer()
        server.useHttps(selfSignedContext().socketFactory, false)
        server.enqueue(MockResponse().setBody("""{"issuer":"x"}"""))
        server.start()

        try {
            val origin = "https://localhost:${server.port}"
            assertFalse(runBlocking { OpenIdProbe(5_000).responds(origin) })
            assertEquals(0, server.requestCount)
        } finally {
            server.shutdown()
        }
    }

    private fun shellCommand(command: String): String =
        ParcelFileDescriptor.AutoCloseInputStream(instrumentation.uiAutomation.executeShellCommand(command))
            .use { it.readBytes().decodeToString() }

    /** A key generated in the Android Keystore comes with a self-signed certificate. */
    private fun selfSignedContext(): SSLContext {
        KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore").apply {
            initialize(
                KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN)
                    .setDigests(
                        KeyProperties.DIGEST_NONE,
                        KeyProperties.DIGEST_SHA256,
                        KeyProperties.DIGEST_SHA384,
                        KeyProperties.DIGEST_SHA512,
                    )
                    .build(),
            )
            generateKeyPair()
        }
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        val keys = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm()).apply { init(store, null) }
        return SSLContext.getInstance("TLS").apply { init(keys.keyManagers, null, null) }
    }

    private companion object {
        const val ALIAS = "shell-test-untrusted"
    }
}
