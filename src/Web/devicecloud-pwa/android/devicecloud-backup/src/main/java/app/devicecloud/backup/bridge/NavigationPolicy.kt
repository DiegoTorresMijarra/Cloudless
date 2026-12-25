package app.devicecloud.backup.bridge

import android.net.Uri

enum class NavigationDecision { LOAD, OPEN_EXTERNALLY, BLOCK }

/**
 * What the Capacitor WebView may navigate to (app-android.md §3.1).
 *
 * The app origin is compared as a literal prefix: `https://localhost:444`, `https://localhost.`,
 * `https://user@localhost` or `HTTPS://localhost` are not the app.
 */
object NavigationPolicy {
    private const val APP_ORIGIN = "https://localhost"

    fun isAppUrl(url: String): Boolean = url == APP_ORIGIN || url.startsWith("$APP_ORIGIN/")

    /** Capacitor's internal routes serve private files at the app origin (`_capacitor_file_`...). */
    fun isInternalProxy(url: String): Boolean = Uri.parse(url).path?.contains("_capacitor_") == true

    fun decide(url: String, isMainFrame: Boolean): NavigationDecision = when {
        isAppUrl(url) -> if (isInternalProxy(url)) NavigationDecision.BLOCK else NavigationDecision.LOAD
        isMainFrame && isHttps(url) -> NavigationDecision.OPEN_EXTERNALLY
        else -> NavigationDecision.BLOCK
    }

    /** Safe to log: never the path, the query, the user info or the payload, which may carry a ticket. */
    fun describe(url: String): String {
        val uri = Uri.parse(url)
        val scheme = uri.scheme?.lowercase() ?: return "invalid URL"
        val host = uri.host
        if ((scheme != "https" && scheme != "http") || host.isNullOrEmpty()) return "$scheme:"
        return if (uri.port == -1) "$scheme://$host" else "$scheme://$host:${uri.port}"
    }

    private fun isHttps(url: String): Boolean =
        url.startsWith("https://", ignoreCase = true) && !Uri.parse(url).authority.isNullOrEmpty()
}
