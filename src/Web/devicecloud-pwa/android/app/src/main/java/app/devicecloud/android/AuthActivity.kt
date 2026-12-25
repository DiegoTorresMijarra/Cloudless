package app.devicecloud.android

import android.app.Activity
import android.app.Application
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.os.Build
import android.os.Bundle
import android.view.WindowInsets
import android.webkit.WebView
import android.widget.FrameLayout
import app.devicecloud.backup.bridge.AuthorizationContract
import app.devicecloud.backup.bridge.AuthorizationPolicy
import app.devicecloud.backup.bridge.AuthorizationWebClient
import app.devicecloud.backup.bridge.AuthorizationWebView

/**
 * The sign-in of ADR-0034: the server's own page in a WebView of the `:auth` process, without Capacitor
 * or any JavaScript interface. It only hands back the callback URL; back closes it without a result.
 */
class AuthActivity : Activity() {
    private var webView: WebView? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // Never in the process of the app, whose cookies it would share.
        check(Application.getProcessName().endsWith(":auth"))
        val allowLoopbackHttp = applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE != 0
        val servers = intent.getStringArrayListExtra(AuthorizationContract.EXTRA_SERVERS).orEmpty()
        val url = intent.getStringExtra(AuthorizationContract.EXTRA_URL)
            ?.let { AuthorizationPolicy.authorizationUrl(it, servers, allowLoopbackHttp) }
        if (url == null) {
            finish()
            return
        }
        AuthorizationWebView.isolate(this)
        val view = WebView(this).also { webView = it }
        AuthorizationWebView.harden(view)
        view.webViewClient = AuthorizationWebClient(servers, allowLoopbackHttp, ::close)
        setContentView(insideSystemBars(view))
        AuthorizationWebView.clear(view) { if (webView === view) view.loadUrl(url) }
    }

    override fun onDestroy() {
        webView?.let { view ->
            webView = null
            view.stopLoading()
            AuthorizationWebView.clear(view) {}
            (view.parent as? FrameLayout)?.removeView(view)
            view.destroy()
        }
        super.onDestroy()
    }

    private fun close(callback: String?) {
        if (callback != null) {
            setResult(RESULT_OK, Intent().putExtra(AuthorizationContract.EXTRA_CALLBACK, callback))
        }
        finish()
    }

    /** From API 35 the window is drawn edge to edge. */
    private fun insideSystemBars(view: WebView) = FrameLayout(this).apply {
        addView(view)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            setOnApplyWindowInsetsListener { container, insets ->
                val bars = insets.getInsets(
                    WindowInsets.Type.systemBars() or WindowInsets.Type.ime() or WindowInsets.Type.displayCutout(),
                )
                container.setPadding(bars.left, bars.top, bars.right, bars.bottom)
                WindowInsets.CONSUMED
            }
        }
    }
}
