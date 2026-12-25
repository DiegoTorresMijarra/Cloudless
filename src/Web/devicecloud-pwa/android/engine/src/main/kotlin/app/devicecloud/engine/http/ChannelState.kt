package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.v1.ProtocolException
import okhttp3.Interceptor
import okhttp3.Request

/** What the interceptors share. */
internal class ChannelState(val servers: ServerAddresses) {
    /** The position in [ServerAddresses.urls] of the last one that answered; null while none has. */
    @Volatile
    var answered: Int? = null

    @Volatile
    var unsupported: ProtocolException? = null

    /** Null when the request is not for the configured server: it gets no token and no retries. */
    fun route(request: Request): Route? {
        val url = request.url
        for (base in servers.urls) {
            if (url.scheme != base.scheme || url.host != base.host || url.port != base.port) continue
            if (url.encodedPath.startsWith(base.encodedPath)) {
                return Route(request.method, url.encodedPath.removePrefix(base.encodedPath))
            }
        }
        return null
    }

    /** After a `426` only the version catalog is asked (app-android.md §11). */
    fun throwIfUnsupported(route: Route?) {
        val rejected = unsupported ?: return
        if (route?.isCatalog == true) return
        // A new instance: the stack of this request, not of the one that got the answer.
        throw ProtocolException(
            rejected.status, rejected.code, rejected.retryable, rejected.retryAfter, rejected.problem, rejected.location,
        )
    }
}

internal fun Interceptor.Chain.isCanceled() = call().isCanceled()
