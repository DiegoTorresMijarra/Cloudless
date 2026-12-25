package app.devicecloud.backup.bridge

import java.net.IDN

/** A configured server: an origin, never a path (app-android.md §3.4). */
data class ServerUrl(val scheme: String, val host: String, val port: Int?) {
    /** Host and port as shown to the user and compared by the WebViews. */
    val authority: String get() = if (port == null) host else "$host:$port"
    val origin: String get() = "$scheme://$authority"

    companion object {
        private val SHAPE = Regex("([A-Za-z]+)://([^/?#@]+?)(?::([0-9]{1,5}))?/?")
        private val LABEL = "[a-z0-9]([a-z0-9-]*[a-z0-9])?"
        private val HOST = Regex("$LABEL(\\.$LABEL)*")
        private val LOOPBACK = setOf("localhost", "127.0.0.1")

        /**
         * Accepts `https://host[:port][/]`, and `http` to loopback when [allowLoopbackHttp] (debug builds).
         * The host comes back in ASCII and lower case, so it can be written in a CSP and a homograph shows
         * as punycode. IPv6 literals are rejected: a CSP source cannot express them.
         */
        fun parse(raw: String, allowLoopbackHttp: Boolean): ServerUrl? {
            val (scheme, rawHost, rawPort) = SHAPE.matchEntire(raw)?.destructured ?: return null
            val host = try {
                IDN.toASCII(rawHost).lowercase()
            } catch (_: IllegalArgumentException) {
                return null
            }
            if (!HOST.matches(host)) return null
            val defaultPort = when (scheme.lowercase()) {
                "https" -> 443
                "http" -> if (allowLoopbackHttp && host in LOOPBACK) 80 else return null
                else -> return null
            }
            val port = rawPort.ifEmpty { null }?.toInt()
            if (port != null && port !in 1..65535) return null
            return ServerUrl(scheme.lowercase(), host, port.takeUnless { it == defaultPort })
        }
    }
}
