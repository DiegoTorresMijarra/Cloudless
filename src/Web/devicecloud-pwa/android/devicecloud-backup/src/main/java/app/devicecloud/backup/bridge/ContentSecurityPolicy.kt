package app.devicecloud.backup.bridge

import java.security.MessageDigest
import java.util.Base64

/** The CSP of the PWA inside the APK (app-android.md §3.2). */
object ContentSecurityPolicy {
    private val INJECTED_SCRIPT =
        Regex("<head>\\s*<script type=\"text/javascript\">(.*?)</script>", RegexOption.DOT_MATCHES_ALL)

    /**
     * Only the origin of each valid URL reaches the policy, so a stored value cannot add directives or
     * sources.
     */
    fun build(serverUrls: List<String>, allowLoopbackHttp: Boolean, inlineScriptHash: String? = null): String {
        val servers = serverUrls.mapNotNull { ServerUrl.parse(it, allowLoopbackHttp)?.origin }
            .distinct()
            .joinToString("") { " $it" }
        val script = inlineScriptHash?.let { " '$it'" }.orEmpty()
        return listOf(
            "default-src 'self'",
            "script-src 'self'$script",
            "style-src 'self' 'unsafe-inline'",
            "img-src 'self' blob: data:$servers",
            "media-src 'self'$servers",
            "connect-src 'self'$servers",
            "font-src 'self'",
            "object-src 'none'",
            "frame-src 'none'",
            "base-uri 'none'",
            "form-action 'none'",
            "require-trusted-types-for 'script'",
            "trusted-types angular angular#bundler",
        ).joinToString("; ")
    }

    /**
     * The hash of the bridge script that Capacitor writes into `index.html` on a WebView without
     * document-start scripts; without it `script-src 'self'` would block the bridge, which has to be there
     * to answer `bridge_unsupported`.
     */
    fun inlineScriptHash(html: String): String? {
        val script = INJECTED_SCRIPT.find(html)?.groupValues?.get(1) ?: return null
        // The HTML parser normalises line breaks before the hash is compared.
        val normalised = script.replace("\r\n", "\n").replace('\r', '\n')
        val digest = MessageDigest.getInstance("SHA-256").digest(normalised.toByteArray())
        return "sha256-" + Base64.getEncoder().encodeToString(digest)
    }
}
