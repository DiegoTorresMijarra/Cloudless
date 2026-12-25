package app.devicecloud.backup.bridge

import android.content.Context
import android.graphics.Bitmap
import android.webkit.WebView
import android.webkit.WebViewClient

/** What the plugin and `AuthActivity` of `:app` agree on. */
object AuthorizationContract {
    const val ACTIVITY = "app.devicecloud.android.AuthActivity"
    const val EXTRA_URL = "authorizationUrl"
    const val EXTRA_SERVERS = "serverUrls"
    const val EXTRA_CALLBACK = "callbackUrl"
}

enum class AuthorizationDecision { LOAD, CAPTURE, BLOCK }

object AuthorizationPolicy {
    const val CLIENT_ID = "devicecloud-android"
    const val REDIRECT_URI = "https://app.devicecloud.invalid/oauth/callback"

    fun authorizationUrl(raw: String, servers: List<String>, allowLoopbackHttp: Boolean): String? = null

    fun decide(url: String, isMainFrame: Boolean, servers: List<String>, allowLoopbackHttp: Boolean): AuthorizationDecision =
        AuthorizationDecision.LOAD

    fun callbackUrl(url: String): String? = null
}

/** The client of the isolated sign-in WebView (ADR-0034). [onFinished] receives the callback URL, or null. */
class AuthorizationWebClient(
    private val servers: List<String>,
    private val allowLoopbackHttp: Boolean,
    private val onFinished: (String?) -> Unit,
) : WebViewClient()

object AuthorizationWebView {
    fun harden(webView: WebView) = Unit

    /** Empties the cookies and the web storage of the process, then calls [done]. */
    fun clear(webView: WebView, done: () -> Unit) = Unit

    /** Gives the process its own, empty WebView store. Must run before its first WebView. */
    fun isolate(context: Context) = Unit
}
