package app.devicecloud.backup.bridge

import android.content.Context

/** The base path Capacitor's `WebView` plugin persists; it must never survive a start (§3.5). */
object WebViewBasePath {
    fun clear(context: Context) = Unit
}
