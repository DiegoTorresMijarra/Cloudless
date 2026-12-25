package app.devicecloud.backup.bridge

import android.annotation.SuppressLint
import android.app.ActivityManager
import android.content.Context
import android.graphics.Bitmap
import android.net.Uri
import android.net.http.SslError
import android.util.Log
import android.webkit.CookieManager
import android.webkit.RenderProcessGoneDetail
import android.webkit.SslErrorHandler
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebSettings
import android.webkit.WebStorage
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.webkit.WebStorageCompat
import androidx.webkit.WebViewFeature
import java.io.ByteArrayInputStream
import java.io.File

/** What the plugin and `AuthActivity` of `:app` agree on. */
object AuthorizationContract {
    const val ACTIVITY = "app.devicecloud.android.AuthActivity"
    const val EXTRA_URL = "authorizationUrl"
    const val EXTRA_SERVERS = "serverUrls"
    const val EXTRA_CALLBACK = "callbackUrl"
}

enum class AuthorizationDecision { LOAD, CAPTURE, BLOCK }

/** What the sign-in of ADR-0034 may open, load and hand back (app-android.md §3.3). */
object AuthorizationPolicy {
    const val CLIENT_ID = "devicecloud-android"
    const val REDIRECT_URI = "https://app.devicecloud.invalid/oauth/callback"

    private val AUTHORIZE = Regex("(https?://[^/?#]+)/connect/authorize\\?([^#\\s]*)", RegexOption.IGNORE_CASE)
    private val WEB = Regex("(https?://[^/?#]+)([/?#].*)?", RegexOption.IGNORE_CASE)

    /** The URL to open, on a configured origin, or null when [raw] is not an authorization request of the app. */
    fun authorizationUrl(raw: String, servers: List<String>, allowLoopbackHttp: Boolean): String? {
        val (authority, query) = AUTHORIZE.matchEntire(raw)?.destructured ?: return null
        val origin = configuredOrigin(authority, servers, allowLoopbackHttp) ?: return null
        val url = "$origin/connect/authorize?$query"
        val parameters = Uri.parse(url)
        if (parameters.getQueryParameters("client_id") != listOf(CLIENT_ID)) return null
        if (parameters.getQueryParameters("redirect_uri") != listOf(REDIRECT_URI)) return null
        return url
    }

    fun decide(url: String, isMainFrame: Boolean, servers: List<String>, allowLoopbackHttp: Boolean): AuthorizationDecision {
        if (isRedirect(url)) return if (isMainFrame) AuthorizationDecision.CAPTURE else AuthorizationDecision.BLOCK
        val authority = WEB.matchEntire(url)?.groupValues?.get(1)
        val isServer = authority != null && configuredOrigin(authority, servers, allowLoopbackHttp) != null
        return if (isServer) AuthorizationDecision.LOAD else AuthorizationDecision.BLOCK
    }

    /** The redirect rebuilt with the parameters of OAuth only, or null when it is not a complete answer. */
    fun callbackUrl(url: String): String? {
        if (!isRedirect(url)) return null
        val uri = Uri.parse(url)
        val values = listOf("code", "error", "state", "iss").associateWith { uri.getQueryParameters(it) }
        if (values.values.any { it.size > 1 }) return null
        val present = values.mapNotNull { (name, value) -> value.singleOrNull()?.takeIf { it.isNotEmpty() }?.let { name to it } }
            .toMap()
        if ("state" !in present || ("code" in present) == ("error" in present)) return null
        return REDIRECT_URI + "?" + present.entries.joinToString("&") { "${it.key}=${Uri.encode(it.value)}" }
    }

    /** Scheme, host, port and path compared literally: the WebView reports canonical URLs. */
    private fun isRedirect(url: String) = url == REDIRECT_URI || url.startsWith("$REDIRECT_URI?")

    private fun configuredOrigin(authority: String, servers: List<String>, allowLoopbackHttp: Boolean): String? =
        ServerUrl.parse(authority, allowLoopbackHttp)?.origin?.takeIf { it in servers }
}

/** The client of the isolated sign-in WebView (ADR-0034). [onFinished] receives the callback URL, or null. */
class AuthorizationWebClient(
    private val servers: List<String>,
    private val allowLoopbackHttp: Boolean,
    private val onFinished: (String?) -> Unit,
) : WebViewClient() {
    private var finished = false

    override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
        val url = request.url.toString()
        return when (decide(url, request.isForMainFrame)) {
            AuthorizationDecision.LOAD -> false
            AuthorizationDecision.CAPTURE -> {
                finish(AuthorizationPolicy.callbackUrl(url))
                true
            }
            AuthorizationDecision.BLOCK -> {
                Log.w(TAG, "Blocked navigation to ${NavigationPolicy.describe(url)}")
                true
            }
        }
    }

    /** Also sees the POSTs that skip `shouldOverrideUrlLoading`, but not their redirects: [onPageStarted] stops those. */
    override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse? {
        if (!request.isForMainFrame || decide(request.url.toString(), true) == AuthorizationDecision.LOAD) return null
        return WebResourceResponse("text/plain", "utf-8", 403, "Forbidden", emptyMap(), ByteArrayInputStream(ByteArray(0)))
    }

    override fun onPageStarted(view: WebView, url: String, favicon: Bitmap?) {
        if (url == "about:blank") return
        val decision = decide(url, true)
        if (decision == AuthorizationDecision.LOAD) return
        view.stopLoading()
        if (decision == AuthorizationDecision.CAPTURE) finish(AuthorizationPolicy.callbackUrl(url))
    }

    override fun onReceivedSslError(view: WebView, handler: SslErrorHandler, error: SslError) = handler.cancel()

    override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
        finish(null)
        return true
    }

    private fun decide(url: String, isMainFrame: Boolean) =
        AuthorizationPolicy.decide(url, isMainFrame, servers, allowLoopbackHttp)

    private fun finish(callback: String?) {
        if (finished) return
        finished = true
        onFinished(callback)
    }

    private companion object {
        const val TAG = "AuthWebClient"
    }
}

/** The WebView of the sign-in: the server's page and nothing of the app. */
object AuthorizationWebView {
    private const val SUFFIX = "auth"
    private var isolated = false

    @Suppress("DEPRECATION")
    fun harden(webView: WebView) {
        webView.settings.apply {
            javaScriptEnabled = true
            domStorageEnabled = true
            allowFileAccess = false
            allowContentAccess = false
            allowFileAccessFromFileURLs = false
            allowUniversalAccessFromFileURLs = false
            javaScriptCanOpenWindowsAutomatically = false
            mixedContentMode = WebSettings.MIXED_CONTENT_NEVER_ALLOW
            setGeolocationEnabled(false)
        }
        CookieManager.getInstance().setAcceptThirdPartyCookies(webView, false)
    }

    /** Empties the cookies and the web storage of the process, then calls [done]. */
    fun clear(webView: WebView, done: () -> Unit) = clear(webView, browsingDataDeletion(), done)

    internal fun clear(webView: WebView, deleteBrowsingData: ((() -> Unit) -> Unit)?, done: () -> Unit) {
        webView.clearCache(true)
        webView.clearHistory()
        @Suppress("DEPRECATION")
        webView.clearFormData()
        WebStorage.getInstance().deleteAllData()
        val removeCookies = {
            CookieManager.getInstance().apply {
                removeAllCookies {
                    flush()
                    done()
                }
            }
            Unit
        }
        if (deleteBrowsingData == null) removeCookies() else deleteBrowsingData(removeCookies)
    }

    /** Everything a site can keep, including what the calls above leave out, where the WebView can. */
    @SuppressLint("RequiresFeature")
    private fun browsingDataDeletion(): ((() -> Unit) -> Unit)? {
        if (!WebViewFeature.isFeatureSupported(WebViewFeature.DELETE_BROWSING_DATA)) return null
        return { then -> WebStorageCompat.deleteBrowsingData(WebStorage.getInstance()) { then() } }
    }

    /** From the process of the app: deletes what a sign-in whose process died left behind. */
    fun removeLeftovers(context: Context) {
        val processes = context.getSystemService(ActivityManager::class.java).runningAppProcesses ?: return
        if (processes.none { it.processName == "${context.packageName}:$SUFFIX" }) store(context).deleteRecursively()
    }

    /**
     * Gives the process its own WebView store, and empties what a sign-in that died may have left.
     * Must run before the first WebView of the process; later calls do nothing.
     */
    fun isolate(context: Context) {
        if (isolated) return
        store(context).deleteRecursively()
        WebView.setDataDirectorySuffix(SUFFIX)
        isolated = true
    }

    private fun store(context: Context) = File(context.dataDir, "app_webview_$SUFFIX")
}

/**
 * One sign-in of the `:auth` process. Its store is emptied before [close]; an Activity the system destroys
 * without that empties it then, unless a newer sign-in is already using it.
 */
class SignInSession(private val webView: WebView, private val close: () -> Unit) {
    private val attempt = ++latest
    private var ending = false

    fun end() {
        if (ending) return
        ending = true
        AuthorizationWebView.clear(webView, close)
    }

    fun destroyed() {
        if (!ending && attempt == latest) AuthorizationWebView.clear(webView) {}
    }

    private companion object {
        /** Only touched on the main thread. */
        var latest = 0
    }
}
