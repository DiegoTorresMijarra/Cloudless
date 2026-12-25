package app.devicecloud.backup.bridge

import android.app.Activity
import android.content.Context
import android.content.pm.PackageInfo
import android.content.res.Configuration
import android.graphics.Color
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import android.widget.TextView
import app.devicecloud.backup.R

/** Why the shell cannot show the app (app-android.md §3.5). */
sealed interface WebViewProblem {
    /** No WebView installed, or the one there is is disabled. */
    data object Missing : WebViewProblem

    data class TooOld(val packageName: String, val version: Int) : WebViewProblem
}

/**
 * The notice that takes the place of the app when the system WebView cannot run it. Only the screen
 * depends on the WebView: the backups in the background do not.
 */
object WebViewNotice {
    /**
     * The oldest Chrome that `ng build` emits for, which `check-webview-minimum.mjs` compares on every
     * `check`; `WEB_MESSAGE_LISTENER` (§3.5) asks for an older one.
     */
    const val MINIMUM_VERSION = 119

    /** It numbers its WebView apart from Chromium. */
    private const val HUAWEI = "com.huawei.webview"
    private const val GOOGLE = "com.google.android.webview"
    private const val CHROME = "com.android.chrome"

    fun current(): WebViewProblem? =
        runCatching { WebView.getCurrentWebViewPackage() }.fold(::problem) { WebViewProblem.Missing }

    /** A version that cannot be read does not block the app. */
    fun problem(provider: PackageInfo?): WebViewProblem? {
        if (provider == null) return WebViewProblem.Missing
        if (provider.packageName == HUAWEI) return null
        val version = provider.versionName?.substringBefore('.')?.toIntOrNull() ?: return null
        return if (version < MINIMUM_VERSION) WebViewProblem.TooOld(provider.packageName, version) else null
    }

    /** Static HTML, without script; the colours are chosen here because an old WebView cannot. */
    fun page(context: Context, packageName: String, night: Boolean): String {
        val name = when {
            packageName == GOOGLE || packageName == "com.android.webview" -> "Android System WebView"
            packageName == CHROME || packageName.startsWith("$CHROME.") -> "Chrome"
            else -> TextUtils.htmlEncode(packageName)
        }
        val update = if (packageName == GOOGLE || packageName == CHROME) {
            "<a href=\"https://play.google.com/store/apps/details?id=$packageName\">" +
                "${context.getString(R.string.webview_store_link)}</a>"
        } else {
            context.getString(R.string.webview_update_from_store)
        }
        val (background, text, link) =
            if (night) Triple("#121212", "#eeeeee", "#8ab4f8") else Triple("#ffffff", "#1c1c1c", "#0b57d0")
        val policy = ContentSecurityPolicy.build(emptyList(), false)
        return """
            <!doctype html>
            <html lang="es">
            <head>
            <meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="$policy">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <style>
            body { background: $background; color: $text; font: 16px/1.5 sans-serif; margin: 24px; overflow-wrap: break-word; }
            a { color: $link; }
            </style>
            </head>
            <body>
            <h1>${context.getString(R.string.webview_outdated_title)}</h1>
            <p>${context.getString(R.string.webview_outdated, "<strong>$name</strong>")}</p>
            <p>$update</p>
            <p>${context.getString(R.string.webview_backups_go_on)}</p>
            </body>
            </html>
        """.trimIndent()
    }

    /** The content of the activity instead of the Capacitor WebView. */
    fun view(activity: Activity, problem: WebViewProblem): View {
        val night = activity.resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK ==
            Configuration.UI_MODE_NIGHT_YES
        val content = when (problem) {
            is WebViewProblem.TooOld -> oldWebView(activity, problem.packageName, night)
            WebViewProblem.Missing -> text(activity, night)
        }
        return FrameLayout(activity).apply {
            // Keeps the notice clear of the system bars, which are drawn over the content on API 35+.
            fitsSystemWindows = true
            setBackgroundColor(Color.parseColor(if (night) "#121212" else "#ffffff"))
            addView(content)
        }
    }

    private fun oldWebView(activity: Activity, packageName: String, night: Boolean) = WebView(activity).apply {
        settings.javaScriptEnabled = false
        settings.allowFileAccess = false
        settings.allowContentAccess = false
        setBackgroundColor(Color.TRANSPARENT)
        webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest) =
                ShellWeb.overrideNavigation(view.context, request.url.toString(), request.isForMainFrame)

            @Deprecated("Deprecated in Java")
            override fun shouldOverrideUrlLoading(view: WebView, url: String) =
                ShellWeb.overrideNavigation(view.context, url, true)
        }
        loadDataWithBaseURL(null, page(activity, packageName, night), "text/html", "utf-8", null)
    }

    private fun text(activity: Activity, night: Boolean) = TextView(activity).apply {
        val margin = (24 * resources.displayMetrics.density).toInt()
        setPadding(margin, margin, margin, margin)
        gravity = Gravity.CENTER_VERTICAL
        textSize = 16f
        setTextColor(Color.parseColor(if (night) "#eeeeee" else "#1c1c1c"))
        text = "${activity.getString(R.string.webview_missing)}\n\n${activity.getString(R.string.webview_backups_go_on)}"
    }
}
