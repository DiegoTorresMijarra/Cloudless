package app.devicecloud.android

import android.content.Intent
import android.database.DatabaseUtils
import android.database.sqlite.SQLiteDatabase
import android.webkit.CookieManager
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.BySelector
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.UiObject2
import androidx.test.uiautomator.Until
import androidx.webkit.WebViewFeature
import app.devicecloud.backup.bridge.AuthorizationPolicy
import app.devicecloud.backup.bridge.WebViewNotice
import app.devicecloud.testing.Screen
import java.io.File
import java.util.Collections
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/**
 * The sign-in of app-android.md §3.3 across the two processes, against a stand-in of the server on the
 * loopback interface (debug builds reach it without TLS).
 */
@RunWith(AndroidJUnit4::class)
class AuthorizationTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val device = UiDevice.getInstance(instrumentation)
    private val server = MockWebServer()
    private val cookiesSent: MutableList<String?> = Collections.synchronizedList(mutableListOf())
    private lateinit var scenario: ActivityScenario<MainActivity>
    private lateinit var shell: Shell
    private lateinit var origin: String

    @Before
    fun start() {
        // With an older WebView there is no app to drive: WebViewNoticeTest.
        assumeTrue("This WebView cannot run the app", WebViewNotice.current() == null)
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest) = respond(request)
        }
        server.start()
        origin = "http://localhost:${server.port}"
        // Not the launcher Intent: the instrumentation may start the Activity on top of one of its own.
        scenario = ActivityScenario.launch(Intent(instrumentation.targetContext, MainActivity::class.java))
        shell = Shell(scenario)
        shell.waitForApp()
        // After the launch so that @After finds everything it closes.
        assumeTrue(
            "The bridge needs WEB_MESSAGE_LISTENER, which this WebView does not have",
            WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER),
        )

        shell.evaluate("Capacitor.Plugins.DeviceCloudBackup.configureServer({ url: '$origin' }); 0")
        find(By.res("android:id/button1").enabled(true)).click()
        shell.waitUntil { shell.await(CONFIGURED_URL) == origin }
        shell.evaluate(
            "window.__callback = null; Capacitor.Plugins.DeviceCloudBackup" +
                ".addListener('authCallback', e => window.__callback = e.url); 0",
        )
    }

    @After
    fun stop() {
        if (::scenario.isInitialized) scenario.close()
        server.shutdown()
    }

    @Test
    fun signInHandsBackTheCallbackAndLeavesNoCookie() {
        openSignIn()
        find(By.text("Entrar")).click()

        assertEquals("resolved", outcome())
        shell.waitUntil { shell.evaluate("window.__callback") is String }
        assertEquals("${AuthorizationPolicy.REDIRECT_URI}?code=abc&state=xyz", shell.evaluate("window.__callback"))
        // The cookie of the sign-in never reaches the WebView of the app.
        assertNull(CookieManager.getInstance().getCookie(origin))

        // And the store of the sign-in was emptied when it closed.
        assertEquals(listOf<String?>(null), cookiesSent.toList())
        assertEquals(0, storedSignInCookies())
    }

    @Test
    fun backCancelsAndTheSignInCanBeRetried() {
        openSignIn()
        find(By.text("Entrar"))
        device.pressBack()

        assertEquals("cancelled_by_user", outcome())
        assertEquals(true, shell.evaluate("window.__callback === null"))
        assertEquals(0, storedSignInCookies())

        openSignIn()
        find(By.text("Entrar")).click()
        assertEquals("resolved", outcome())
    }

    @Test
    fun navigationsOutsideTheServerAreBlocked() {
        openSignIn()

        listOf("Fuera", "Esquema", "Casi").forEach { find(By.text(it)).click() }

        // The page is still there and its own redirect is the only one that ends the sign-in.
        find(By.text("Entrar")).click()
        assertEquals("resolved", outcome())
        shell.waitUntil { shell.evaluate("window.__callback") is String }
        assertEquals("${AuthorizationPolicy.REDIRECT_URI}?code=abc&state=xyz", shell.evaluate("window.__callback"))
    }

    @Test
    fun comingBackThroughTheIconKeepsTheSignInOpen() {
        openSignIn()
        find(By.text("Entrar"))
        val launcher = Intent(Intent.ACTION_MAIN)
            .addCategory(Intent.CATEGORY_LAUNCHER)
            .setClass(instrumentation.targetContext, MainActivity::class.java)

        device.pressHome()
        instrumentation.targetContext.startActivity(Intent(launcher).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        find(By.text("Entrar"))
        // A second shell on top of the task closes itself: the identifier keeps the scenario from following it.
        scenario.onActivity { it.startActivity(Intent(launcher).setIdentifier("again")) }
        find(By.text("Entrar")).click()

        assertEquals("resolved", outcome())
    }

    @Test
    fun aUrlOfAnotherServerOpensNothing() {
        startSignIn("https://evil.example/connect/authorize?$QUERY")

        assertEquals("invalid_server_url", outcome())
        assertEquals(0, cookiesSent.size)
    }

    /** Reads a copy of the cookie store of the `:auth` process, which is only on disk by now. */
    private fun storedSignInCookies(): Int {
        val context = instrumentation.targetContext
        val files = File(context.dataDir, "app_webview_auth").walk().filter { it.name.startsWith("Cookies") }.toList()
        check(files.isNotEmpty()) { "The sign-in left no cookie store to read" }
        val copy = File(context.cacheDir, "sign-in-cookies").apply { deleteRecursively(); mkdirs() }
        files.forEach { it.copyTo(File(copy, it.name)) }
        return SQLiteDatabase.openDatabase(File(copy, "Cookies").path, null, SQLiteDatabase.OPEN_READWRITE).use {
            DatabaseUtils.longForQuery(it, "SELECT COUNT(*) FROM cookies WHERE name = 'dc.auth'", null).toInt()
        }
    }

    private fun openSignIn() = startSignIn("$origin/connect/authorize?$QUERY")

    private fun startSignIn(url: String) {
        shell.evaluate(
            "window.__signIn = null; Capacitor.Plugins.DeviceCloudBackup.openAuthorization({ url: '$url' })" +
                ".then(() => window.__signIn = 'resolved', e => window.__signIn = e.code); 0",
        )
    }

    private fun outcome(): Any? {
        shell.waitUntil { shell.evaluate("window.__signIn") is String }
        return shell.evaluate("window.__signIn")
    }

    private fun find(selector: BySelector): UiObject2 =
        checkNotNull(device.wait(Until.findObject(selector), TIMEOUT_MILLIS)) {
            "Not on screen: $selector. ${Screen.describe("authorization")}"
        }

    private fun respond(request: RecordedRequest): MockResponse {
        val path = request.path.orEmpty()
        return when {
            path == "/.well-known/openid-configuration" -> MockResponse().setBody("""{"issuer":"$origin"}""")
            path.startsWith("/connect/authorize") -> {
                cookiesSent += request.getHeader("Cookie")
                MockResponse()
                    .addHeader("Content-Type", "text/html; charset=utf-8")
                    .addHeader("Set-Cookie", "dc.auth=secret; Path=/; HttpOnly; Max-Age=600")
                    .setBody(LOGIN_PAGE)
            }
            else -> MockResponse().setResponseCode(404)
        }
    }

    private companion object {
        const val TIMEOUT_MILLIS = 30_000L
        const val QUERY = "client_id=devicecloud-android" +
            "&redirect_uri=https%3A%2F%2Fapp.devicecloud.invalid%2Foauth%2Fcallback&response_type=code&state=xyz"
        const val CONFIGURED_URL =
            "Capacitor.Plugins.DeviceCloudBackup.getShellConfig().then(c => c.serverUrls[0])"
        val LOGIN_PAGE = """
            <!doctype html><meta name="viewport" content="width=device-width">
            <p><a href="https://evil.example/">Fuera</a></p>
            <p><a href="intent://x#Intent;end">Esquema</a></p>
            <p><a href="${AuthorizationPolicy.REDIRECT_URI}/x?code=bad&state=xyz">Casi</a></p>
            <p><a href="${AuthorizationPolicy.REDIRECT_URI}?code=abc&state=xyz">Entrar</a></p>
        """.trimIndent()
    }
}
