package app.devicecloud.backup.bridge

import android.content.Context
import android.webkit.WebResourceResponse

/** What the shell's `BridgeWebViewClient` does with navigations and requests. */
object ShellWeb {
    /** Returns true when the WebView must not load [url]. */
    fun overrideNavigation(context: Context, url: String, isMainFrame: Boolean): Boolean = false

    fun intercept(
        url: String,
        isMainFrame: Boolean,
        serverUrls: () -> List<String>,
        allowLoopbackHttp: Boolean,
        documentStartScript: Boolean,
        local: () -> WebResourceResponse?,
    ): WebResourceResponse? = local()
}
