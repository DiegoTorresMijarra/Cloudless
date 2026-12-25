package app.devicecloud.backup.bridge

import android.content.Context
import com.getcapacitor.plugin.WebView

/**
 * The base path Capacitor's `WebView` plugin persists; Capacitor reads it while creating the bridge, so it
 * has to be removed before that (app-android.md §3.5).
 */
object WebViewBasePath {
    fun clear(context: Context) {
        context.getSharedPreferences(WebView.WEBVIEW_PREFS_NAME, Context.MODE_PRIVATE)
            .edit()
            .remove(WebView.CAP_SERVER_PATH)
            .commit()
    }
}
