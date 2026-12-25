package app.devicecloud.engine.http

import java.io.IOException
import java.util.concurrent.atomic.AtomicBoolean
import okhttp3.Interceptor
import okhttp3.Request
import okhttp3.Response

/** Marks, in a network interceptor, that a connection was obtained: before that, nothing can have reached the server. */
internal class SentMarker : AtomicBoolean()

/**
 * Sends to the last URL that answered and moves to the other one on network errors only. A request is sent to the second URL at once
 * only when it did not reach the first one and may be repeated.
 */
internal class ServerSelectionInterceptor(private val state: ChannelState) : Interceptor {
    @Volatile
    private var current = 0

    override fun intercept(chain: Interceptor.Chain): Response {
        val request = chain.request()
        if (!state.servers.isAllowed(request.url)) throw IOException("Only https is allowed.")
        val route = state.route(request) ?: return chain.proceed(request)

        val urls = state.servers.urls
        val start = current
        var tried = 1
        while (true) {
            val index = (start + tried - 1) % urls.size
            val marker = SentMarker()
            try {
                val response = chain.proceed(request.on(index, route, marker))
                current = index
                state.answered = index
                return response
            } catch (e: IOException) {
                if (chain.isCanceled()) throw e
                current = (index + 1) % urls.size
                if (tried >= urls.size || marker.get() || route.isNeverRepeated) throw e
                tried++
            }
        }
    }

    private fun Request.on(index: Int, route: Route, marker: SentMarker): Request {
        val base = state.servers.urls[index]
        val target = base.newBuilder()
            .encodedPath(base.encodedPath + route.path)
            .encodedQuery(url.encodedQuery)
            .build()
        return newBuilder().url(target).tag(SentMarker::class.java, marker).build()
    }
}
