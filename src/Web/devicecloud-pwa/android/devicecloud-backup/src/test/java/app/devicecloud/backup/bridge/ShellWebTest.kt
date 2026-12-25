package app.devicecloud.backup.bridge

import android.app.Application
import android.content.Intent
import android.webkit.WebResourceResponse
import androidx.test.core.app.ApplicationProvider
import java.io.ByteArrayInputStream
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.shadows.ShadowSystemClock
import java.time.Duration
import org.robolectric.Shadows.shadowOf

@RunWith(RobolectricTestRunner::class)
class ShellWebTest {
    private val application: Application = ApplicationProvider.getApplicationContext()
    private val servers = listOf("https://nas.local:8443")

    private fun html(body: String = "<html><head></head></html>", mimeType: String = "text/html") =
        WebResourceResponse(mimeType, "UTF-8", 200, "OK", mapOf("Cache-Control" to "no-cache"), ByteArrayInputStream(body.toByteArray()))

    private fun intercept(
        url: String,
        isMainFrame: Boolean = true,
        local: () -> WebResourceResponse? = { html() },
    ) = ShellWeb.intercept(url, isMainFrame, { servers }, false, local)

    @Before
    fun leaveTheBrowserLimitBehind() = ShadowSystemClock.advanceBy(Duration.ofSeconds(10))

    private fun csp(response: WebResourceResponse?) = response?.responseHeaders?.get("Content-Security-Policy")

    @Test
    fun putsTheCspOfTheConfiguredServerOnEveryRouteOfTheApp() {
        val expected = ContentSecurityPolicy.build(servers, allowLoopbackHttp = false)
        val urls = listOf("https://localhost/", "https://localhost/index.html", "https://localhost/files/abc")

        assertEquals(urls.map { expected }, urls.map { csp(intercept(it)) })
    }

    @Test
    fun keepsTheHeadersOfTheLocalServer() =
        assertEquals("no-cache", intercept("https://localhost/")?.responseHeaders?.get("Cache-Control"))

    @Test
    fun allowsTheBridgeScriptCapacitorInjectsIntoThePage() {
        val page = "<html><head>\n<script type=\"text/javascript\">bridge()</script>\n</head></html>"
        val response = intercept("https://localhost/", local = { html(page) })

        assertEquals(
            ContentSecurityPolicy.build(servers, false, ContentSecurityPolicy.inlineScriptHash(page)),
            csp(response),
        )
        assertEquals(page, response?.data?.bufferedReader()?.readText())
    }

    @Test
    fun refusesAMainFrameLoadFromAnotherOriginWithoutAskingCapacitor() {
        var asked = false
        val response = intercept("https://evil.example/", local = { asked = true; null })

        assertEquals(403 to false, response?.statusCode to asked)
    }

    @Test
    fun refusesCapacitorsInternalRoutesEvenAsSubresources() {
        var asked = false
        val response = intercept(
            "https://localhost/_capacitor_file_/data/x",
            isMainFrame = false,
            local = { asked = true; html() },
        )

        assertEquals(403 to false, response?.statusCode to asked)
    }

    @Test
    fun leavesSubresourcesOfTheServerToTheNetwork() =
        assertNull(intercept("https://nas.local:8443/api/me", isMainFrame = false, local = { null }))

    @Test
    fun opensAnotherHttpsSiteInTheSystemBrowser() {
        val overridden = ShellWeb.overrideNavigation(application, "https://evil.example/x", isMainFrame = true)

        val intent = shadowOf(application).nextStartedActivity
        assertEquals(true, overridden)
        assertEquals(Intent.ACTION_VIEW to "https://evil.example/x", intent?.action to intent?.dataString)
        assertEquals(setOf(Intent.CATEGORY_BROWSABLE), intent?.categories)
    }

    /** An app with a filter for the host of the server must not receive the URL: it may carry a ticket. */
    @Test
    fun onlyABrowserCanReceiveTheLink() {
        ShellWeb.overrideNavigation(application, "https://nas.example/dl?ticket=x", isMainFrame = true)

        val selector = shadowOf(application).nextStartedActivity?.selector
        assertEquals(
            listOf(Intent.ACTION_VIEW, "https:", setOf(Intent.CATEGORY_BROWSABLE)),
            listOf(selector?.action, selector?.dataString, selector?.categories),
        )
    }

    @Test
    fun aPhoneWithoutABrowserIsNotAFailure() {
        shadowOf(application).checkActivities(true)

        assertEquals(true, ShellWeb.overrideNavigation(application, "https://evil.example/x", true))
    }

    @Test
    fun aPageCannotOpenTheBrowserOverAndOver() {
        fun open(path: String): String? {
            ShellWeb.overrideNavigation(application, "https://example.com/$path", true)
            return shadowOf(application).nextStartedActivity?.dataString
        }
        ShadowSystemClock.advanceBy(Duration.ofSeconds(10))

        val first = open("a")
        val second = open("b")
        ShadowSystemClock.advanceBy(Duration.ofSeconds(2))
        val later = open("c")

        assertEquals(listOf("https://example.com/a", null, "https://example.com/c"), listOf(first, second, later))
    }

    @Test
    fun opensNothingForARejectedScheme() {
        val urls = listOf("data:text/html,x", "blob:https://localhost/1", "intent://x#Intent;end", "file:///sdcard/a")

        assertEquals(urls.map { true }, urls.map { ShellWeb.overrideNavigation(application, it, true) })
        assertNull(shadowOf(application).nextStartedActivity)
    }

    @Test
    fun letsTheWebViewLoadTheApp() {
        assertEquals(false, ShellWeb.overrideNavigation(application, "https://localhost/", true))
        assertNull(shadowOf(application).nextStartedActivity)
    }
}
