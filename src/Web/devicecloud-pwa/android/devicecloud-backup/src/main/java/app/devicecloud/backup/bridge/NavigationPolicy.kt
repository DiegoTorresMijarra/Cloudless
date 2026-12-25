package app.devicecloud.backup.bridge

enum class NavigationDecision { LOAD, OPEN_EXTERNALLY, BLOCK }

/** What the Capacitor WebView may navigate to (app-android.md §3.1). */
object NavigationPolicy {
    fun isAppUrl(url: String): Boolean = false

    fun isInternalProxy(url: String): Boolean = false

    fun decide(url: String, isMainFrame: Boolean): NavigationDecision = NavigationDecision.BLOCK

    fun describe(url: String): String = url
}
