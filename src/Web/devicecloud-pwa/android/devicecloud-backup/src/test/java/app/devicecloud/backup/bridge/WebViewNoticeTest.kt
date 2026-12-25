package app.devicecloud.backup.bridge

import android.app.Activity
import android.content.Intent
import android.content.pm.PackageInfo
import android.view.View
import android.view.ViewGroup
import android.webkit.WebView
import android.widget.TextView
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.shadows.ShadowWebView

@RunWith(RobolectricTestRunner::class)
class WebViewNoticeTest {
    private val activity: Activity = Robolectric.buildActivity(Activity::class.java).setup().get()

    @Before
    fun forgetTheBrowserOpenings() = ShellWeb.forgetBrowserOpenings()

    private fun provider(versionName: String?, packageName: String = GOOGLE) = PackageInfo().also {
        it.packageName = packageName
        it.versionName = versionName
    }

    private inline fun <reified T : View> find(view: View): T? =
        generateSequence(listOf(view)) { level ->
            level.filterIsInstance<ViewGroup>().flatMap { group -> (0 until group.childCount).map(group::getChildAt) }
                .ifEmpty { null }
        }.flatten().filterIsInstance<T>().firstOrNull()

    private fun oldWebViewNotice(): WebView {
        val webView = find<WebView>(WebViewNotice.view(activity, WebViewProblem.TooOld(GOOGLE, 74)))
        assertNotNull("the notice has no WebView", webView)
        return webView!!
    }

    @Test
    fun aWebViewBelowTheMinimumIsTooOld() = assertEquals(
        WebViewProblem.TooOld(GOOGLE, 74),
        WebViewNotice.problem(provider("74.0.3729.185")),
    )

    @Test
    fun theMinimumAndTheNewerOnesRunTheApp() = assertEquals(
        listOf(true, false, false),
        listOf(-1, 0, 1).map { WebViewNotice.problem(provider("${WebViewNotice.MINIMUM_VERSION + it}.0.0.0")) != null },
    )

    /** Huawei numbers its WebView apart from Chromium, so its version says nothing either. */
    @Test
    fun aVersionThatCannotBeReadDoesNotBlockTheApp() {
        val unreadable = listOf(
            provider(null),
            provider(""),
            provider("beta"),
            provider("99999999999999999999.1"),
            provider("12.0.4.1", "com.huawei.webview"),
        )

        assertEquals(unreadable.map { null }, unreadable.map(WebViewNotice::problem))
        assertEquals(WebViewProblem.TooOld(GOOGLE, 1), WebViewNotice.problem(provider("1.0")))
    }

    @Test
    fun noProviderMeansThereIsNoWebView() = assertEquals(WebViewProblem.Missing, WebViewNotice.problem(null))

    @Test
    fun asksTheSystemForTheWebViewInUse() {
        ShadowWebView.setCurrentWebViewPackage(provider("74.0.3729.185"))

        assertEquals(WebViewProblem.TooOld(GOOGLE, 74), WebViewNotice.current())
    }

    @Test
    fun thePageNamesThePackageToUpdate() {
        val names = listOf(GOOGLE, "com.android.webview", "com.android.chrome", "org.example.<view>")

        assertEquals(
            listOf("Android System WebView", "Android System WebView", "Chrome", "org.example.&lt;view&gt;"),
            names.map { Regex("<strong>(.*?)</strong>").find(WebViewNotice.page(activity, it, false))?.groupValues?.get(1) },
        )
    }

    @Test
    fun thePageHasTheCspOfTheShellAndNoScript() {
        val page = WebViewNotice.page(activity, GOOGLE, false)

        assertTrue(page, page.contains("""http-equiv="Content-Security-Policy" content="${ContentSecurityPolicy.build(emptyList(), false)}""""))
        assertTrue(page, page.contains("""lang="es""""))
        assertFalse(page, page.contains("<script", ignoreCase = true))
    }

    @Test
    fun onlyThePackagesOfTheStoreAreLinked() {
        val names = listOf(GOOGLE, "com.android.chrome", "com.android.webview")

        assertEquals(
            listOf("$STORE$GOOGLE", "${STORE}com.android.chrome", null),
            names.map { Regex("href=\"(.*?)\"").find(WebViewNotice.page(activity, it, false))?.groupValues?.get(1) },
        )
    }

    /** An old WebView ignores `prefers-color-scheme`, so the colours are chosen here. */
    @Test
    fun thePageIsDarkAtNight() = assertEquals(
        listOf(true, false),
        listOf(true, false).map { WebViewNotice.page(activity, GOOGLE, it).contains("background: #121212") },
    )

    @Test
    fun anOldWebViewShowsThePageWithoutJavaScript() {
        val webView = oldWebViewNotice()

        assertFalse(webView.settings.javaScriptEnabled)
        assertTrue(shadowOf(webView).lastLoadDataWithBaseURL.data.contains("Android System WebView"))
    }

    @Test
    fun theStoreLinkOpensOutsideTheWebView() {
        val webView = oldWebViewNotice()

        @Suppress("DEPRECATION")
        val taken = shadowOf(webView).webViewClient.shouldOverrideUrlLoading(webView, "$STORE$GOOGLE")
        val started: Intent? = shadowOf(activity.application).nextStartedActivity

        assertTrue(taken)
        assertEquals("$STORE$GOOGLE", started?.dataString)
    }

    @Test
    fun withoutAWebViewTheNoticeIsText() {
        val view = WebViewNotice.view(activity, WebViewProblem.Missing)

        assertNull(find<WebView>(view))
        assertTrue(find<TextView>(view)?.text?.contains("Android System WebView") == true)
    }

    private companion object {
        const val GOOGLE = "com.google.android.webview"
        const val STORE = "https://play.google.com/store/apps/details?id="
    }
}
