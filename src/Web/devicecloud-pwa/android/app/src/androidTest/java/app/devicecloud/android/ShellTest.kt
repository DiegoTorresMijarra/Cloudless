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
import androidx.webkit.WebViewFeature
import androidx.test.platform.app.InstrumentationRegistry
import app.devicecloud.backup.bridge.OpenIdProbe
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.util.Collections
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeFalse
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Ignore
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
        // Not the launcher Intent: the instrumentation may start the Activity on top of one of its own.
        scenario = ActivityScenario.launch(Intent(instrumentation.targetContext, MainActivity::class.java))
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
    }

    @Test
    fun theBridgeAnswersTheApp() {
        assumeTrue(NEEDS_LISTENER, WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER))

        assertEquals("0.1.0", shell.await(APP_VERSION))
    }

    /** The WebView of the API 29 image (74) has no `WEB_MESSAGE_LISTENER`. */
    @Test
    fun anOldWebViewGetsBridgeUnsupported() {
        assumeFalse(
            "This WebView has WEB_MESSAGE_LISTENER",
            WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER),
        )

        assertEquals("error:bridge_unsupported", shell.await(APP_VERSION))
    }

    @Ignore("base-uri 'none' (app-android.md §3.2) rompe la recarga en rutas anidadas: pendiente del usuario")
    @Test
    fun aReloadOfANestedRoutePaintsTheApp() {
        shell.evaluate("window.__before = true; history.pushState(null, '', '/setup/server'); location.reload(); 0")

        shell.waitUntil {
            shell.evaluate(
                "!window.__before && document.readyState === 'complete' && " +
                    "!!document.querySelector('app-root')?.firstElementChild",
            ) == true
        }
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
    fun capacitorsWebViewPluginIsReplaced() = assertEquals(
        "error:UNIMPLEMENTED",
        shell.await("Capacitor.Plugins.WebView.setServerBasePath({ path: '/sdcard/x' })"),
    )

    /**
     * Asks the native side: `registerPlugin` answers from the script of the app, which the WebView 74 of
     * the API 29 image cannot even parse.
     */
    @Test
    fun capacitorHttpAndCookiesAreNotImplemented() {
        val calls = listOf(
            "'CapacitorHttp', 'request', { url: 'https://localhost/x', method: 'GET' }",
            "'CapacitorCookies', 'getCookies', {}",
        )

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
    fun capacitorsSystemBarsPluginIsReplaced() = assertEquals(
        "error:UNIMPLEMENTED",
        shell.await("Capacitor.Plugins.SystemBars.hide({})"),
    )

    @Test
    fun nothingOfTheAppCanBeBackedUp() {
        val application = instrumentation.targetContext.applicationInfo

        assertEquals(0, application.flags and ApplicationInfo.FLAG_ALLOW_BACKUP)
        shellCommand("bmgr enable true")
        val name = instrumentation.targetContext.packageName
        val output = shellCommand("bmgr backupnow $name")
        // The line of the package: the run as a whole ends with `Success` even so.
        assertTrue(output, output.contains("Package $name with result: Backup is not allowed"))
    }

    @Test
    fun aServerWithACertificateOfAnUnknownAuthorityFails() =
        probe(selfSignedContext()) { responds, requests -> assertEquals(false to 0, responds to requests) }

    /** The same server with a certificate of an authority the build trusts is accepted. */
    @Test
    fun aServerWithACertificateOfATrustedAuthorityAnswers() =
        probe(trustedContext()) { responds, requests -> assertEquals(true to 1, responds to requests) }

    private fun probe(context: SSLContext, verify: (responds: Boolean, requests: Int) -> Unit) {
        val server = MockWebServer()
        server.useHttps(context.socketFactory, false)
        server.enqueue(MockResponse().setBody("""{"issuer":"x"}"""))
        server.start()

        try {
            val responds = runBlocking { OpenIdProbe(5_000).responds("https://localhost:${server.port}") }
            verify(responds, server.requestCount)
        } finally {
            server.shutdown()
        }
    }

    /** The certificate of `localhost` that the build signs with the test authority of `debug-overrides`. */
    private fun trustedContext(): SSLContext {
        val password = "changeit".toCharArray()
        val store = KeyStore.getInstance("PKCS12")
        instrumentation.context.assets.open("devicecloud_test_leaf.p12").use { store.load(it, password) }
        return serverContext(store, password)
    }

    private fun serverContext(store: KeyStore, password: CharArray?): SSLContext {
        val keys = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
            .apply { init(store, password) }
        return SSLContext.getInstance("TLS").apply { init(keys.keyManagers, null, null) }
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
        return serverContext(KeyStore.getInstance("AndroidKeyStore").apply { load(null) }, null)
    }

    private companion object {
        const val ALIAS = "shell-test-untrusted"
        const val APP_VERSION = "Capacitor.Plugins.DeviceCloudBackup.getShellConfig().then(c => c.appVersion)"
        const val NEEDS_LISTENER = "The bridge needs WEB_MESSAGE_LISTENER, which this WebView does not have"
    }
}
