package app.devicecloud.engine.http

import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/**
 * The configured server: the primary URL and the alternative one (app-android.md §3.4). Only `https`; `http` to loopback when
 * [allowLoopbackHttp], which only debug builds set.
 */
class ServerAddresses(primary: String, alternative: String? = null, val allowLoopbackHttp: Boolean = false) {
    /** With a trailing slash, so that routes resolve under the path of the server. */
    internal val urls: List<HttpUrl> = listOfNotNull(primary, alternative).map(::parse)

    internal fun isAllowed(url: HttpUrl): Boolean = url.isHttps || (allowLoopbackHttp && url.host in LOOPBACK)

    // The messages never repeat the address: it may carry a password.
    private fun parse(text: String): HttpUrl {
        val url = requireNotNull(text.toHttpUrlOrNull()) { "Not a server URL." }
        require(isAllowed(url)) { "The server URL must use https." }
        require(url.username.isEmpty() && url.password.isEmpty() && url.query == null && url.fragment == null) {
            "The server URL cannot carry credentials, a query or a fragment."
        }
        return if (url.pathSegments.last().isEmpty()) url else url.newBuilder().addPathSegment("").build()
    }

    private companion object {
        val LOOPBACK = setOf("localhost", "127.0.0.1", "::1")
    }
}
