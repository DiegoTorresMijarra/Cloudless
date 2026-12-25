package app.devicecloud.backup.bridge

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.SystemClock
import android.util.Log
import android.webkit.WebResourceResponse
import java.io.ByteArrayInputStream

/** What the shell's `BridgeWebViewClient` does with navigations and requests. */
object ShellWeb {
    private const val TAG = "ShellWeb"
    private const val CSP_HEADER = "Content-Security-Policy"
    private const val BROWSER_INTERVAL_MILLIS = 2_000L
    private var browserOpenedAt: Long? = null

    /** Each test of Robolectric starts its clock at the same instant. */
    @Synchronized
    internal fun forgetBrowserOpenings() {
        browserOpenedAt = null
    }

    /** Returns true when the WebView must not load [url]. */
    fun overrideNavigation(context: Context, url: String, isMainFrame: Boolean): Boolean =
        when (NavigationPolicy.decide(url, isMainFrame)) {
            NavigationDecision.LOAD -> false
            NavigationDecision.OPEN_EXTERNALLY -> {
                openInBrowser(context, url)
                true
            }
            NavigationDecision.BLOCK -> {
                Log.w(TAG, "Blocked navigation to ${NavigationPolicy.describe(url)}")
                true
            }
        }

    /**
     * [local] is Capacitor's own interception. It is not asked about its internal proxy routes nor about a
     * main frame load from another origin (which also covers the POSTs that skip
     * `shouldOverrideUrlLoading`). Every response of the app origin carries the CSP.
     */
    fun intercept(
        url: String,
        isMainFrame: Boolean,
        serverUrls: () -> List<String>,
        allowLoopbackHttp: Boolean,
        local: () -> WebResourceResponse?,
    ): WebResourceResponse? {
        val isApp = NavigationPolicy.isAppUrl(url)
        if (NavigationPolicy.isInternalProxy(url) || (isMainFrame && !isApp)) {
            Log.w(TAG, "Blocked request to ${NavigationPolicy.describe(url)}")
            return forbidden()
        }
        val response = local() ?: return null
        if (!isApp) return response

        var scriptHash: String? = null
        if (response.mimeType == "text/html") {
            val page = response.data.use { it.readBytes() }
            scriptHash = ContentSecurityPolicy.inlineScriptHash(page.decodeToString())
            response.data = ByteArrayInputStream(page)
        }
        val servers = try {
            serverUrls()
        } catch (error: Exception) {
            // Without the configured servers the policy allows none of them.
            Log.w(TAG, "Could not read the configured servers: ${error.javaClass.simpleName}")
            emptyList()
        }
        response.responseHeaders = response.responseHeaders.orEmpty()
            .filterKeys { !it.equals(CSP_HEADER, ignoreCase = true) } +
            (CSP_HEADER to ContentSecurityPolicy.build(servers, allowLoopbackHttp, scriptHash))
        return response
    }

    /** A page must not be able to send the user to the browser over and over. */
    @Synchronized
    private fun mayOpenBrowser(): Boolean {
        val now = SystemClock.elapsedRealtime()
        if (browserOpenedAt?.let { now - it in 0 until BROWSER_INTERVAL_MILLIS } == true) return false
        browserOpenedAt = now
        return true
    }

    private fun openInBrowser(context: Context, url: String) {
        if (!mayOpenBrowser()) {
            Log.w(TAG, "Too many links, not opened: ${NavigationPolicy.describe(url)}")
            return
        }
        val intent = Intent(Intent.ACTION_VIEW, Uri.parse(url).normalizeScheme())
            .addCategory(Intent.CATEGORY_BROWSABLE)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        // Only browsers match: an app with a filter for the host of the URL does not receive it.
        intent.selector = Intent(Intent.ACTION_VIEW)
            .addCategory(Intent.CATEGORY_BROWSABLE)
            .setData(Uri.fromParts("https", "", null))
        try {
            context.startActivity(intent)
        } catch (_: ActivityNotFoundException) {
            Log.w(TAG, "No app can open ${NavigationPolicy.describe(url)}")
        }
    }

    private fun forbidden() = WebResourceResponse(
        "text/plain",
        "utf-8",
        403,
        "Forbidden",
        emptyMap(),
        ByteArrayInputStream(ByteArray(0)),
    )
}
