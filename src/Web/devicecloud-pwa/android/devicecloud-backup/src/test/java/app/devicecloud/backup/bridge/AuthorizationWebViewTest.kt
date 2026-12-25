package app.devicecloud.backup.bridge

import android.net.Uri
import android.net.http.SslError
import android.webkit.CookieManager
import android.webkit.SslErrorHandler
import android.webkit.WebResourceRequest
import android.webkit.WebSettings
import android.webkit.WebView
import androidx.test.core.app.ApplicationProvider
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.shadow.api.Shadow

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
        org.robolectric.shadows.ShadowLooper.idleMainLooper()

        assertEquals(null to true, cookies.getCookie("https://nas.local") to done)
    }
}
