package app.devicecloud.backup.bridge

import android.app.ActivityManager
import android.app.Application
import android.content.Context
import android.net.Uri
import android.net.http.SslError
import android.webkit.CookieManager
import android.webkit.SslErrorHandler
import android.webkit.WebResourceRequest
import android.webkit.WebSettings
import android.webkit.WebView
import androidx.test.core.app.ApplicationProvider
import java.io.File
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.shadow.api.Shadow
import org.robolectric.shadows.ShadowLooper

@RunWith(RobolectricTestRunner::class)
class AuthorizationWebViewTest {
    private val redirect = "https://app.devicecloud.invalid/oauth/callback"
    private val finished = mutableListOf<String?>()
    private val client = AuthorizationWebClient(listOf("https://nas.local"), false, finished::add)
    private var stops = 0
    private val view = object : WebView(ApplicationProvider.getApplicationContext()) {
        override fun stopLoading() {
            stops++
        }
    }

    private fun request(url: String, mainFrame: Boolean = true) = object : WebResourceRequest {
        override fun getUrl() = Uri.parse(url)
        override fun isForMainFrame() = mainFrame
        override fun isRedirect() = false
        override fun hasGesture() = false
        override fun getMethod() = "GET"
        override fun getRequestHeaders() = emptyMap<String, String>()
    }

    private fun overrides(url: String) = client.shouldOverrideUrlLoading(view, request(url))

    @Test
    fun capturesTheRedirectWithoutLoadingIt() {
        assertTrue(overrides("$redirect?code=a&state=s"))
        overrides("$redirect?code=b&state=s")

        assertEquals(listOf<String?>("$redirect?code=a&state=s"), finished)
    }

    @Test
    fun loadsTheServerAndBlocksTheRestWithoutEnding() {
        assertEquals(
            listOf(false, true, true),
            listOf("https://nas.local/login", "https://evil.example/", "market://x").map(::overrides),
        )
        assertEquals(emptyList<String?>(), finished)
    }

    @Test
    fun answersMainFrameRequestsThatLeaveTheServerItself() {
        fun status(url: String, mainFrame: Boolean = true) =
            client.shouldInterceptRequest(view, request(url, mainFrame))?.statusCode

        assertEquals(
            listOf(403, 403, null, null),
            listOf(
                status("https://evil.example/form"),
                status("$redirect?code=a&state=s"),
                status("https://nas.local/connect/authorize"),
                status("https://cdn.example/x.js", mainFrame = false),
            ),
        )
    }

    @Test
    fun capturesARedirectThatOnlyShowsWhenThePageStarts() {
        client.onPageStarted(view, "$redirect?code=a&state=s", null)

        assertEquals(listOf<String?>("$redirect?code=a&state=s"), finished)
    }

    @Test
    fun stopsAPageOfAnotherOrigin() {
        client.onPageStarted(view, "https://evil.example/", null)
        client.onPageStarted(view, "about:blank", null)

        assertEquals(1, stops)
        assertEquals(emptyList<String?>(), finished)
    }

    @Test
    fun cancelsEveryCertificateError() {
        val handler = Shadow.newInstanceOf(SslErrorHandler::class.java)

        client.onReceivedSslError(view, handler, Shadow.newInstanceOf(SslError::class.java))

        assertTrue(shadowOf(handler).wasCancelCalled())
    }

    @Test
    fun hasNoAccessToFilesContentOrInterfaces() {
        AuthorizationWebView.harden(view)
        val settings = view.settings

        assertEquals(
            listOf(true, true, false, false, false, false, false, WebSettings.MIXED_CONTENT_NEVER_ALLOW),
            listOf(
                settings.javaScriptEnabled,
                settings.domStorageEnabled,
                settings.allowFileAccess,
                settings.allowContentAccess,
                @Suppress("DEPRECATION") settings.allowFileAccessFromFileURLs,
                @Suppress("DEPRECATION") settings.allowUniversalAccessFromFileURLs,
                settings.javaScriptCanOpenWindowsAutomatically,
                settings.mixedContentMode,
            ),
        )
    }

    @Test
    fun clearsTheCookiesBeforeGoingOn() {
        val cookies = CookieManager.getInstance()
        cookies.setCookie("https://nas.local", "__Host-dc.auth=v; Secure; Path=/")
        var done = false

        AuthorizationWebView.clear(view) { done = true }
        ShadowLooper.idleMainLooper()

        assertEquals(null to true, cookies.getCookie("https://nas.local") to done)
    }

    @Test
    fun endingASignInEmptiesItsStoreBeforeClosingOnce() {
        signInCookie()
        val cookiesAtClose = mutableListOf<String?>()
        val session = SignInSession(view) { cookiesAtClose += storedCookie() }

        session.end()
        session.end()
        ShadowLooper.idleMainLooper()

        assertEquals(listOf<String?>(null), cookiesAtClose)
    }

    @Test
    fun aLateDestroyKeepsTheStoreOfTheNewerSignIn() {
        val older = SignInSession(view) {}
        val newer = SignInSession(view) {}
        signInCookie()

        older.destroyed()
        ShadowLooper.idleMainLooper()
        assertEquals("__Host-dc.auth=v", storedCookie())

        newer.destroyed()
        ShadowLooper.idleMainLooper()
        assertNull(storedCookie())
    }

    @Test
    fun theAppRemovesWhatADeadSignInLeftUnlessOneIsRunning() {
        val context = ApplicationProvider.getApplicationContext<Application>()
        val store = File(context.dataDir, "app_webview_auth/Default").apply { mkdirs() }
        File(store, "Cookies").writeText("x")
        val own = File(context.dataDir, "app_webview").apply { mkdirs() }

        runningProcesses(context, context.packageName, "${context.packageName}:auth")
        AuthorizationWebView.removeLeftovers(context)
        assertTrue(store.exists())

        runningProcesses(context, context.packageName)
        AuthorizationWebView.removeLeftovers(context)
        assertEquals(false to true, store.parentFile!!.exists() to own.exists())
    }

    @Test
    fun clearAlsoDeletesTheBrowsingDataWhereSupported() {
        val steps = mutableListOf<String>()

        AuthorizationWebView.clear(view, { then -> steps += "delete"; then() }) { steps += "done" }
        ShadowLooper.idleMainLooper()

        assertEquals(listOf("delete", "done"), steps)
    }

    private fun signInCookie() =
        CookieManager.getInstance().setCookie("https://nas.local", "__Host-dc.auth=v; Secure; Path=/")

    private fun storedCookie(): String? = CookieManager.getInstance().getCookie("https://nas.local")

    private fun runningProcesses(context: Context, vararg names: String) =
        shadowOf(context.getSystemService(ActivityManager::class.java)).setProcesses(
            names.map { name -> ActivityManager.RunningAppProcessInfo().also { it.processName = name } },
        )
}
