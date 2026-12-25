package app.devicecloud.android

import android.graphics.Bitmap
import android.net.http.SslError
import android.util.Log
import android.webkit.SslErrorHandler
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import app.devicecloud.backup.bridge.AgentGraph
import app.devicecloud.backup.bridge.NavigationPolicy
import app.devicecloud.backup.bridge.ShellWeb
import com.getcapacitor.Bridge
import com.getcapacitor.BridgeWebViewClient
import kotlinx.coroutines.runBlocking

/** Capacitor's client with the shell's navigation policy and CSP (app-android.md §3). */
class ShellWebViewClient(private val bridge: Bridge) : BridgeWebViewClient(bridge) {
    private val graph = AgentGraph.of(bridge.context)

    // Capacitor's own policy is never consulted: it compares only scheme and host and allows data: and blob:.
    override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean =
        ShellWeb.overrideNavigation(view.context, request.url.toString(), request.isForMainFrame)

    @Deprecated("Deprecated in Java")
    override fun shouldOverrideUrlLoading(view: WebView, url: String): Boolean =
        ShellWeb.overrideNavigation(view.context, url, isMainFrame = true)

    override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse? =
        ShellWeb.intercept(
            request.url.toString(),
            request.isForMainFrame,
            // Runs on a thread of the WebView, never on the main one.
            { runBlocking { graph.serverUrls() } },
            graph.allowLoopbackHttp,
        ) { super.shouldInterceptRequest(view, request) }

    /** The loads that skip `shouldOverrideUrlLoading` (POST, history...) end here. */
    override fun onPageStarted(view: WebView, url: String, favicon: Bitmap?) {
        if (url == "about:blank" || NavigationPolicy.isAppUrl(url)) {
            super.onPageStarted(view, url, favicon)
            return
        }
        Log.w(TAG, "Left ${NavigationPolicy.describe(url)}")
        view.stopLoading()
        view.loadUrl(bridge.appUrl)
    }

    override fun onReceivedSslError(view: WebView, handler: SslErrorHandler, error: SslError) = handler.cancel()

    private companion object {
        const val TAG = "ShellWebViewClient"
    }
}
