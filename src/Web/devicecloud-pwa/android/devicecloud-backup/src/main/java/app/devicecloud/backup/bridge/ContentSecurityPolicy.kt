package app.devicecloud.backup.bridge

/** The CSP of the PWA inside the APK (app-android.md §3.2). */
object ContentSecurityPolicy {
    fun build(serverUrls: List<String>, allowLoopbackHttp: Boolean, inlineScriptHash: String? = null): String = ""

    fun inlineScriptHash(html: String): String? = null
}
