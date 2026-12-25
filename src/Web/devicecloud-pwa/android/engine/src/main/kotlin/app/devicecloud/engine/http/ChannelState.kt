package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.v1.ProtocolException
import java.util.concurrent.atomic.AtomicBoolean
import okhttp3.Interceptor
import okhttp3.Request

/** What the interceptors share. */
internal class ChannelState(val servers: ServerAddresses, val protocolVerdict: (accepted: Boolean) -> Unit) {
    /** The position in [ServerAddresses.urls] of the last one that answered; null while none has. */
    @Volatile
    var answered: Int? = null

    @Volatile
    var unsupported: ProtocolException? = null

    private val accepted = AtomicBoolean()

    fun refused(error: ProtocolException) {
        unsupported = error
        protocolVerdict(false)
    }

    /** Neither the catalog nor the token say anything of the protocol of the app. Told once: a `426` ends the channel. */
    fun answered(route: Route?) {
        if (route == null || route.isCatalog || route.path == "connect/token" || unsupported != null) return
        if (accepted.compareAndSet(false, true)) protocolVerdict(true)
    }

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
