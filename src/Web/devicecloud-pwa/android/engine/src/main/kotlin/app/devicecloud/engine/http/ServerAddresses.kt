package app.devicecloud.engine.http

import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl

/**
 * The configured server: the primary URL and the alternative one (app-android.md §3.4). Only `https`; `http` to loopback when
 * [allowLoopbackHttp], which only debug builds set.
 */
class ServerAddresses(primary: String, alternative: String? = null, val allowLoopbackHttp: Boolean = false) {
    internal val urls: List<HttpUrl> = listOfNotNull(primary, alternative).map { it.toHttpUrl() }
}
